// TLADe Terminal for Sierra Chart — the chart symbol's root, for TerminalView::tickerOf (ES / MES → SPX, NQ / MNQ → NDX).
#pragma once
#include <string>

namespace tlade_sierra {

/// ATAS's RootOf (TLADeTerminalATAS.cs) with Quantower's leading '/' or '@' trimmed: the leading letters, less a futures
/// month letter (FGHJKMNQUVXZ) when digits follow. Sierra's forms: "ESZ26_FUT_CME" and "ESZ6.CME" → ES, "ES 12-26" → ES
/// (a space follows the letters, no month letter to drop), "MNQH6-CME" → MNQ.
inline std::string RootOf(const std::string& instrument)
{
    std::string s;
    size_t b = instrument.find_first_not_of(" \t\r\n"), e = instrument.find_last_not_of(" \t\r\n");
    if (b != std::string::npos) s = instrument.substr(b, e - b + 1);
    for (auto& c : s) if (c >= 'a' && c <= 'z') c = (char)(c - 'a' + 'A');
    size_t start = s.find_first_not_of("/@");
    s = start == std::string::npos ? std::string() : s.substr(start);
    size_t i = 0;
    while (i < s.size() && s[i] >= 'A' && s[i] <= 'Z') i++;
    std::string letters = s.substr(0, i);
    bool digitsFollow = i < s.size() && s[i] >= '0' && s[i] <= '9';
    if (digitsFollow && letters.size() > 1 && std::string("FGHJKMNQUVXZ").find(letters.back()) != std::string::npos)
        letters.pop_back();
    return letters;
}

} // namespace tlade_sierra
