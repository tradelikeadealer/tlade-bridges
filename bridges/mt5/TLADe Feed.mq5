//+------------------------------------------------------------------+
//| TLADe Feed — downloads the TLADe levels for the TLADe Levels      |
//| indicator (prototype, 26/11/2026).                                |
//| MetaTrader does not let an indicator go on the internet, so this  |
//| service does it: every few minutes it asks TLADe for the SPX and  |
//| NDX levels and leaves them in the common files folder, where the  |
//| indicator reads them. It only reads: no orders, no settings.      |
//|                                                                    |
//| Two ways to the levels:                                            |
//|  1. MetaTrader's own WebRequest. Needs, in Tools > Options >       |
//|     Expert Advisors > Allow WebRequest for listed URL:             |
//|     https://europe-west1-omggex.cloudfunctions.net                 |
//|  2. Windows' own internet library (wininet.dll), when WebRequest   |
//|     fails: on some machines recent MetaTrader builds cannot reach  |
//|     Google-hosted HTTPS servers (1009 / 5203, MQL5 forum, 2026).   |
//|     Needs "Allow DLL imports", in Options and in the service's     |
//|     own properties.                                                |
//+------------------------------------------------------------------+
#property service
#property copyright "TLADe — tradelikeadealer.com"
#property version   "1.11"

#import "wininet.dll"
long InternetOpenW(string agent, uint accessType, string proxy, string proxyBypass, uint flags);
long InternetOpenUrlW(long internet, string url, string headers, uint headersLength, uint flags, long context);
int  InternetReadFile(long file, uchar &buffer[], uint toRead, uint &read);
int  HttpQueryInfoW(long request, uint infoLevel, ushort &buffer[], uint &bufferLength, uint &index);
int  InternetCloseHandle(long handle);
#import

input string ApiKey         = "";   // TLADe API key (empty: the free levels, 3 trading days old)
input int    RefreshMinutes = 3;    // How often to ask TLADe, in minutes

const string FEED_HOST = "europe-west1-omggex.cloudfunctions.net";
bool g_viaWindows = false;   // WebRequest failed once: Windows' library from then on

string ReadCommon(const string fn)
{
   if(!FileIsExist(fn, FILE_COMMON)) return "";
   int h = FileOpen(fn, FILE_READ | FILE_TXT | FILE_ANSI | FILE_COMMON);
   if(h == INVALID_HANDLE) return "";
   string s = FileReadString(h);
   FileClose(h);
   return s;
}

// GET through wininet.dll. Returns the HTTP status (-1: no answer); body and raw headers by reference.
int WindowsGet(const string url, const string extraHeaders, string &body, string &headers)
{
   body = ""; headers = "";
   long net = InternetOpenW("TLADe-MT5/1.1", 0 /* preconfig: the system's proxy settings */, "", "", 0);
   if(net == 0) { Print("TLADe Feed: Windows internet library not available"); return -1; }
   // RELOAD | NO_CACHE_WRITE | PRAGMA_NOCACHE | NO_COOKIES | NO_UI: always the server's answer, nothing kept.
   uint flags = 0x80000000 | 0x04000000 | 0x00000100 | 0x00080000 | 0x00000200;
   long req = InternetOpenUrlW(net, url, extraHeaders, extraHeaders == "" ? 0 : 0xFFFFFFFF, flags, 0);
   int status = -1;
   if(req != 0)
   {
      ushort hb[]; ArrayResize(hb, 8192);
      uint len = 8192 * 2, idx = 0;
      if(HttpQueryInfoW(req, 22 /* HTTP_QUERY_RAW_HEADERS_CRLF */, hb, len, idx) != 0)
      {
         headers = ShortArrayToString(hb, 0, (int)(len / 2));
         int sp = StringFind(headers, " ");
         status = (int)StringToInteger(StringSubstr(headers, sp + 1, 3));
      }
      uchar all[], buf[]; ArrayResize(buf, 16384);
      uint got = 0;
      while(InternetReadFile(req, buf, 16384, got) != 0 && got > 0)
      {
         int old = ArraySize(all);
         ArrayResize(all, old + (int)got);
         ArrayCopy(all, buf, old, 0, (int)got);
      }
      body = CharArrayToString(all, 0, WHOLE_ARRAY, CP_UTF8);
      InternetCloseHandle(req);
   }
   else Print("TLADe Feed: the Windows library could not open the address");
   InternetCloseHandle(net);
   return status;
}

bool Fetch(const string ticker)
{
   // net=1: with a key, the API adds the net GEX of each wall and CW 1 / PW 1 (row N:), so the walls are numbered as in the
   // terminal (26/11/2026). Only this indicator asks for it; the free mode never carries it.
   string url = "https://" + FEED_HOST + "/indicatorData?ticker=" + ticker + (ApiKey == "" ? "&mode=free" : "&net=1");
   string headers = (ApiKey == "" ? "" : "X-API-Key: " + ApiKey + "\r\n");
   string body = "", resultHeaders = "";
   int code = -1;
   if(!g_viaWindows)
   {
      char data[], result[];
      ResetLastError();
      code = WebRequest("GET", url, headers, 15000, data, result, resultHeaders);
      int err = GetLastError();
      if(code == -1 && err == 4014 && !MQLInfoInteger(MQL_DLLS_ALLOWED))
      {
         Print("TLADe Feed: allow https://" + FEED_HOST + " in Tools > Options > Expert Advisors > Allow WebRequest");
         return false;
      }
      if(code == -1 || code >= 1000)
      {
         if(!MQLInfoInteger(MQL_DLLS_ALLOWED))
         {
            Print("TLADe Feed: this MetaTrader cannot reach TLADe (", code, ", error ", err, "). Allow DLL imports for the service and it will use Windows' own connection.");
            return false;
         }
         Print("TLADe Feed: WebRequest failed (", code, ", error ", err, "): using Windows' own connection from now on");
         g_viaWindows = true;
      }
      else body = CharArrayToString(result, 0, WHOLE_ARRAY, CP_UTF8);
   }
   if(g_viaWindows) code = WindowsGet(url, headers, body, resultHeaders);
   if(code == -1) return false;
   if(code != 200)
   {
      Print("TLADe Feed: ", ticker, " answered ", code, ": ", StringSubstr(body, 0, 140));
      return false;
   }
   if(StringSubstr(body, 0, 2) != "S:")
   {
      Print("TLADe Feed: ", ticker, " sent something that is not the levels: ", StringSubstr(body, 0, 80));
      return false;
   }
   StringReplace(body, "\r", " ");
   StringReplace(body, "\n", " ");
   string h = resultHeaders;
   StringToLower(h);
   bool live = StringFind(h, "x-tlade-mode: live") >= 0;
   string fn = "TLADe\\feed_" + ticker + ".txt";
   if(ReadCommon(fn) != body)
   {
      int f = FileOpen(fn, FILE_WRITE | FILE_TXT | FILE_ANSI | FILE_COMMON);
      if(f == INVALID_HANDLE) { Print("TLADe Feed: cannot write ", fn, ", error ", GetLastError()); return false; }
      FileWriteString(f, body);
      FileClose(f);
      GlobalVariableSet("TLADe." + ticker + ".stamp", (double)TimeGMT());
      Print("TLADe Feed: ", ticker, " levels updated (", live ? "live" : "delayed", g_viaWindows ? ", through Windows" : "", ")");
   }
   GlobalVariableSet("TLADe." + ticker + ".live", live ? 1.0 : 0.0);
   GlobalVariableSet("TLADe." + ticker + ".asked", (double)TimeGMT());
   return true;
}

void OnStart()
{
   FolderCreate("TLADe", FILE_COMMON);
   Print("TLADe Feed: started, ", ApiKey == "" ? "free levels (3 trading days old)" : "with your API key", ", every ", RefreshMinutes,
         " min, DLL imports ", MQLInfoInteger(MQL_DLLS_ALLOWED) ? "allowed" : "not allowed");
   int pause = MathMax(1, RefreshMinutes) * 60;
   while(!IsStopped())
   {
      Fetch("SPX");
      Fetch("NDX");
      for(int i = 0; i < pause && !IsStopped(); i++) Sleep(1000);
   }
   Print("TLADe Feed: stopped");
}
