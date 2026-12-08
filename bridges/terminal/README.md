# TLADe Terminal — the terminal's view on your platform (beta)

**TLADe Terminal 1.0.0** draws on your chart what the TLADe terminal draws on its own:

- the **GEX column** on the left, TOT GEX (call / put) or NET GEX, as the terminal's two tabs;
- the **GEX levels** the terminal selects for the chart, with the same count and range settings (Levels 2–30, expected-move arena or a percent of the price), plus Zero Gamma, Max Pain, Delta Flip, Vol Bands, Expected Move, Charm Magnet and the day's high / low;
- the **Analysis column** on the right: the gamma range, the reclaim and target stages with their Hold / Break %;
- the **H1 displacement lines** (worldlines); breakouts, FVG, session AVWAP, session boxes and PDH / PDL / PWH / PWL are in the settings, off by default.

It is **beta**, and it does **not** replace the TLADe GEX indicators you already use: it installs next to them, under its own name, and both can stay on the same chart.

One calculation behind every platform: the terminal's own rules, ported and checked against the terminal on archived sessions before each release.

| Platform | Download | Instruments |
|---|---|---|
| NinjaTrader 8 | `TLADe-Terminal-NT8.zip` | ES, MES, NQ, MNQ |
| ATAS | `TLADe-Terminal-ATAS.zip` | ES, MES, NQ, MNQ |
| Quantower | `TLADe-Terminal-Quantower.zip` | ES, MES, NQ, MNQ |
| MotiveWave (macOS, Windows, Linux) | `TLADeTerminalMW.jar` | ES, MES, NQ, MNQ |
| Sierra Chart | `TLADe-Terminal-SierraChart.zip` | ES, MES, NQ, MNQ |
| MetaTrader 5 | `TLADe-Terminal-MT5.zip` | US 500 / US 100 CFDs |

All downloads: [latest release](https://github.com/tradelikeadealer/tlade-bridges/releases/latest).

## Your API key

Every edition downloads the levels itself with your TLADe API key: TLADe terminal → Indicators → API key. Paste it in the
indicator's **"API key (from TLADe Terminal)"** setting. With a Premium plan the levels are live; otherwise they are the
publication of three days ago.

## Install

Use a 1 to 5 minute chart. The indicator reads the platform's own candles for the day's range, the H1 lines and Hold / Break; on longer candles the H1 lines and the structures stay off, and the indicator says so.

**NinjaTrader 8**
1. Control Center → Tools → Import → NinjaScript Add-On → `TLADe-Terminal-NT8.zip`.
2. Chart → Indicators → **TLADe Terminal** → paste the API key.

**ATAS**
1. Close ATAS (it locks the DLL while a chart uses it).
2. Unzip and copy `TLADeTerminalATAS.dll` into `%APPDATA%\ATAS\Indicators`. Start ATAS.
3. Chart → Indicators → **TLADe Terminal** → paste the API key.

**Quantower**
1. Close Quantower. Unzip and copy `TLADeTerminalQT.dll` into `<Quantower>\Settings\Scripts\Indicators\TLADeTerminal\` (create the folder).
2. Start Quantower → chart → Indicators → **TLADe Terminal** → paste the API key.

**MotiveWave**
1. Copy `TLADeTerminalMW.jar` into your `MotiveWave Extensions` folder and restart MotiveWave.
2. Chart → Study → TLADe → **TLADe Terminal** → paste the API key in the study settings.

**Sierra Chart**
1. Close Sierra Chart. Unzip and copy `TLADe_Terminal_64.dll` into the Data folder (for example `C:\SierraChart\Data`).
2. Chart → Analysis → Studies → Add Custom Study → **TLADe Terminal** → paste the API key in the first input.

**MetaTrader 5**
1. File → Open Data Folder → unzip `TLADe-Terminal-MT5.zip` there: it puts the indicator in `MQL5\Indicators\TLADe` and its DLL in `MQL5\Libraries`.
2. Navigator → Refresh → drag **TLADe Terminal** onto a US 500 or US 100 chart.
3. Common tab: tick **Allow DLL imports** (the DLL downloads the levels and draws the view). Inputs tab: paste the API key.
4. The levels are futures levels moved to your CFD: on a cash CFD by the published ES−SPX / NQ−NDX spread, plus the *Fine offset* input if your broker's CFD sits a few points away.

## Known differences from the terminal

The rules are the terminal's; what differs comes from the candles your platform provides.

- **Micro contracts.** MES / MNQ candles can differ from ES / NQ by a tick at the extremes, enough to move a Hold / Break % by a point or two. Compare on ES / NQ.
- **Holiday half sessions.** A platform that builds its own daily bar for a CME half session (Thanksgiving) can show a different daily breakout for as long as that breakout is the latest one.
- **MetaTrader 5.** A CFD's high and low differ from the future's by a few points, and a CFD has tick volume only: the H1 lines and a Hold / Break row can differ slightly. The CFD candles in the CME maintenance hour (17:00–17:59 ET) are left out.

## Source

`calc/` is the shared .NET calculation (NinjaTrader, ATAS, Quantower); `mw/calc` and `sierra/calc` are its Java and C++ copies,
checked line for line against it. Each platform folder holds its indicator and, where it ships one, the built file.

- ATAS / Quantower: `dotnet build -c Release` against your platform's assemblies (paths in the `.csproj`).
- MotiveWave: `mw/build.sh` against the MotiveWave SDK.
- Sierra Chart / MetaTrader 5: `build.cmd` with Visual Studio's C++ tools (MetaTrader 5 also compiles the `.mq5` with MetaEditor).
