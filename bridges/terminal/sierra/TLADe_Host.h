// TLADe Terminal — what the Windows hosts share around the calc library: the API fetch (WinHTTP on a thread of its own)
// and the chart's candles → the closed 5m bars the calculations read. Used by the Sierra Chart study
// (TLADe_Terminal.cpp) and the MetaTrader 5 DLL (tools/indicatorV3/mt5/TLADe_Terminal_MT5.cpp): one copy, two hosts.
//
// Fetch: GET indicatorData?ticker=X&v=3 with the X-API-Key header, 8 s timeouts, every TerminalView::FetchEverySec; the
// key is wiped from memory after use and never logged.
// Bars, as ATAS: the chart's closed candles (the forming one is left out) → 5m buckets (the last bucket only once the
// candle after it has opened) → the last 5 days and the daily bars. The 5m drawings stay off on a chart whose candles are
// longer than 5 minutes (ATAS's median-gap rule) and on a chart that shows only the regular session (Quantower's rule,
// read from the bars).
#pragma once

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <process.h>
#include <winhttp.h>

#include <algorithm>
#include <cstdint>
#include <mutex>
#include <string>
#include <vector>

#include "calc/tlade_calc.h"

#pragma comment(lib, "winhttp.lib")

namespace tlade_host {

using namespace tlade;

inline void Wipe(std::string& s)
{
    if (!s.empty()) SecureZeroMemory(&s[0], s.size());
    s.clear();
}
inline void Wipe(std::wstring& s)
{
    if (!s.empty()) SecureZeroMemory(&s[0], s.size() * sizeof(wchar_t));
    s.clear();
}

inline std::string Trim(const std::string& s)
{
    size_t a = 0, b = s.size();
    while (a < b && (unsigned char)s[a] <= 32) ++a;
    while (b > a && (unsigned char)s[b - 1] <= 32) --b;
    return s.substr(a, b - a);
}

inline int64_t UtcNowMs()
{
    FILETIME ft;
    GetSystemTimeAsFileTime(&ft);
    ULARGE_INTEGER u; u.LowPart = ft.dwLowDateTime; u.HighPart = ft.dwHighDateTime;
    return (int64_t)(u.QuadPart / 10000ULL) - 11644473600000LL;   // 100 ns since 1601 → ms since 1970
}

// ── Fetch: TerminalView.Fetch (TLADeView.cs) in WinHTTP ──────────────────────────────────────────────────────
// Returns the body, or "" with the error: the HTTP status and the server's answer (as the C#'s "(int)StatusCode + ' ' +
// body"), else the network failure.
inline std::string FetchPayload(const std::wstring& userAgent, const std::string& ticker, std::string& apiKey, std::string& error)
{
    error.clear();
    std::string body;
    HINTERNET session = WinHttpOpen(userAgent.c_str(), WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
        WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    HINTERNET connection = NULL, request = NULL;
    auto fail = [&](const char* what)
    {
        error = std::string(what) + " failed (Windows error " + std::to_string(GetLastError()) + ")";
    };
    do
    {
        if (!session) { fail("WinHttpOpen"); break; }
        WinHttpSetTimeouts(session, 8000, 8000, 8000, 8000);
        DWORD protocols = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2;
        WinHttpSetOption(session, WINHTTP_OPTION_SECURE_PROTOCOLS, &protocols, sizeof(protocols));
        // TerminalView::ApiUrl = https://europe-west1-omggex.cloudfunctions.net/indicatorData
        connection = WinHttpConnect(session, L"europe-west1-omggex.cloudfunctions.net", INTERNET_DEFAULT_HTTPS_PORT, 0);
        if (!connection) { fail("connect"); break; }
        std::wstring path = L"/indicatorData?ticker=" + std::wstring(ticker.begin(), ticker.end()) + L"&v=3";
        request = WinHttpOpenRequest(connection, L"GET", path.c_str(), NULL, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, WINHTTP_FLAG_SECURE);
        if (!request) { fail("request"); break; }
        std::wstring headers = L"X-API-Key: " + std::wstring(apiKey.begin(), apiKey.end()) + L"\r\n";
        BOOL sent = WinHttpSendRequest(request, headers.c_str(), (DWORD)headers.size(), WINHTTP_NO_REQUEST_DATA, 0, 0, 0);
        DWORD sendError = sent ? 0 : GetLastError();
        Wipe(headers);
        if (!sent) { SetLastError(sendError); fail("the request"); break; }
        if (!WinHttpReceiveResponse(request, NULL)) { fail("the response"); break; }
        DWORD status = 0, size = sizeof(status);
        WinHttpQueryHeaders(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status, &size, WINHTTP_NO_HEADER_INDEX);
        char buf[16384];
        for (;;)
        {
            DWORD n = 0;
            if (!WinHttpReadData(request, buf, sizeof(buf), &n)) { fail("reading the response"); break; }
            if (n == 0) break;
            body.append(buf, n);
            if (body.size() > 32u * 1024u * 1024u) { error = "the response exceeds 32 MB"; break; }
        }
        if (!error.empty()) { body.clear(); break; }
        if (status != 200) { error = std::to_string(status) + " " + body; body.clear(); }
    } while (false);
    if (request) WinHttpCloseHandle(request);
    if (connection) WinHttpCloseHandle(connection);
    if (session) WinHttpCloseHandle(session);
    return body;
}

// The fetch timer of ATAS (System.Threading.Timer, at 0 then every FetchEverySec) as a thread: it fetches, hands the
// answer over, and waits FetchEverySec or its stop event.
struct Fetcher
{
    HANDLE thread = NULL, stop = NULL;
    std::wstring userAgent;
    std::string ticker, key;
    std::mutex lock;
    bool ready = false;
    std::string json, error;

    explicit Fetcher(const wchar_t* ua) : userAgent(ua) { }
    ~Fetcher() { Stop(); }

    static unsigned __stdcall Run(void* p)
    {
        Fetcher& f = *static_cast<Fetcher*>(p);
        do
        {
            std::string err, body;
            try { body = FetchPayload(f.userAgent, f.ticker, f.key, err); }
            catch (...) { err = "the request could not be completed"; }
            {
                std::lock_guard<std::mutex> g(f.lock);
                f.ready = true; f.json = std::move(body); f.error = std::move(err);
            }
        } while (WaitForSingleObject(f.stop, (DWORD)TerminalView::FetchEverySec * 1000u) == WAIT_TIMEOUT);
        return 0;
    }

    bool Start(const std::string& t, const std::string& apiKey)
    {
        Stop();
        ticker = t; key = apiKey;
        stop = CreateEventW(NULL, TRUE, FALSE, NULL);
        if (stop) thread = reinterpret_cast<HANDLE>(_beginthreadex(NULL, 0, Run, this, 0, NULL));
        if (thread) return true;
        if (stop) { CloseHandle(stop); stop = NULL; }
        Wipe(key);
        return false;
    }

    void Stop()
    {
        if (stop) SetEvent(stop);
        if (thread) { WaitForSingleObject(thread, INFINITE); CloseHandle(thread); thread = NULL; }
        if (stop) { CloseHandle(stop); stop = NULL; }
        Wipe(key);
        std::lock_guard<std::mutex> g(lock);
        ready = false; json.clear(); error.clear();
    }

    bool Take(std::string& outJson, std::string& outError)
    {
        std::lock_guard<std::mutex> g(lock);
        if (!ready) return false;
        ready = false;
        outJson = std::move(json); outError = std::move(error);
        json.clear(); error.clear();
        return true;
    }
};

// True when bar starts spanning more than a day all fall in 09:30–16:15 ET: no Globex hour at all (the Quantower port's
// rule, read from the data, not from the platform's session settings).
inline bool RthOnly(const std::vector<int64_t>& starts, size_t from)
{
    if (starts.size() - from < 2 || starts.back() - starts[from] < 26 * 3600000LL) return false;
    for (size_t i = from; i < starts.size(); i++)
    {
        int m = Worldlines::etMins(starts[i]);
        if (m < 570 || m >= 975) return false;
    }
    return true;
}

// The chart's candles, kept as the chart grows: start times in Unix ms (UTC) and the closed ones as bars, then the 5m
// bars, the last 5 days and the daily bars the calculations read.
struct BarFeed
{
    static constexpr int64_t FiveMs = 300000LL;

    std::vector<int64_t> ms;
    std::vector<Bar5> closed;
    int64_t lastBucket = INT64_MIN;
    bool hasBars = false, fine = true;
    std::string barsNote;
    std::vector<Bar5> bars5, daily;

    /// n candles 0..n-1, the last one still forming. startAt(i): candle i's start, Unix ms UTC; barAt(i, start): candle i
    /// as a Bar5. full: the platform rebuilt its candles. Reads only the candles from the last one read before (the
    /// forming candle is read again: a replaced bar keeps its slot). True when a new 5m bucket has closed: the
    /// calculations run.
    template <class StartAt, class BarAt>
    bool Update(int n, bool full, StartAt startAt, BarAt barAt)
    {
        if (n < 2) return false;
        if (full || n < (int)ms.size()) { ms.clear(); closed.clear(); }
        if (!ms.empty()) ms.pop_back();
        for (int i = (int)ms.size(); i < n; i++) ms.push_back(startAt(i));
        for (int i = (int)closed.size(); i < n - 1; i++) closed.push_back(barAt(i, ms[i]));

        // The chart's own step: the median gap between candle starts. Above 5 minutes a candle holds several 5m bars.
        std::vector<int64_t> gaps;
        for (int i = std::max(1, n - 200); i < n; i++) gaps.push_back(ms[i] - ms[i - 1]);
        std::sort(gaps.begin(), gaps.end());
        bool coarse = !(gaps.empty() || gaps[gaps.size() / 2] <= FiveMs);
        bool chartRth = RthOnly(ms, (size_t)std::max(0, n - 2000));
        fine = !coarse && !chartRth;
        barsNote = chartRth ? "the chart is set to RTH: switch it to the full session (ETH) for the H1 lines and the structures"
                 : coarse ? "the chart's candles are longer than 5 minutes: use a 1m to 5m chart for the H1 lines and the structures" : "";

        auto five = TerminalView::to5m(closed);
        // The last 5m bucket is closed when the forming candle opened at or after its end.
        if (!five.empty() && five.back().T + FiveMs > ms[n - 1]) five.pop_back();
        if (five.empty()) return false;
        int64_t last = five.back().T;
        if (last == lastBucket && hasBars) return false;
        lastBucket = last;
        bars5 = TerminalView::lastDays(five, 5);
        daily = TerminalView::dailyFrom(five);
        hasBars = true;
        return true;
    }

    void Clear()
    {
        ms.clear(); closed.clear(); bars5.clear(); daily.clear();
        lastBucket = INT64_MIN; hasBars = false; fine = true; barsNote.clear();
    }
};

} // namespace tlade_host
