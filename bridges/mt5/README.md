# TLADe GEX Levels — MetaTrader 5 (US 500 / US 100 CFDs)

**Status: Beta — built by TLADe, tested on IG (MetaTrader 5 build 6332) with the US 500 and US Tech 100 cash CFDs**

The TLADe GEX levels on a MetaTrader 5 chart of a US 500 or US 100 CFD: Call and
Put Walls numbered as in the terminal, Zero Gamma, Max Pain, Delta Flip, Expected
Move (Globex and RTH), Vol Bands, Charm Magnet and the GEX profile behind the
candles. The levels are the ones the TLADe terminal shows; the indicator only moves
them to your CFD's price scale.

## Two programs, and why

- **TLADe Feed** (a service) downloads the levels from the TLADe API every 3
  minutes and keeps them on your PC for the charts. One service feeds every chart.
- **TLADe Levels** (an indicator) draws them on a US 500 or US 100 chart.

MetaTrader 5 does not let an indicator download from the internet; a service can.

## Download

- [TLADe-MT5.zip](https://github.com/tradelikeadealer/tlade-bridges/releases/download/latest/TLADe-MT5.zip) — compiled programs and source, already in MetaTrader's `MQL5` folder layout.
- Source: [`TLADe Feed.mq5`](TLADe%20Feed.mq5), [`TLADe Levels.mq5`](TLADe%20Levels.mq5).

## Requirements

- MetaTrader 5 on Windows.
- A US 500 or US 100 CFD, on the cash index or on the future. The index is
  recognised from the symbol name (`500`, `SPX`, `S&P` / `100`, `NAS`, `NDX`,
  `TEC`); for any other name pick it in the indicator's settings.
- A TLADe API key for the live levels (TLADe Terminal → Indicators: the same key as
  the NinjaTrader and ATAS indicators). Without a key the service downloads the free
  levels, three trading days old.

## Install

1. In MetaTrader 5: **File → Open Data Folder**. Unzip `TLADe-MT5.zip` there, so
   that its `MQL5` folder merges with yours (`MQL5\Services\TLADe\` and
   `MQL5\Indicators\TLADe\`).
2. **Tools → Options → Expert Advisors**: tick *Allow WebRequest for listed URL*
   and add `https://europe-west1-omggex.cloudfunctions.net`. Click outside the
   field before pressing OK, or MetaTrader does not keep it.
3. **Navigator** → right-click → *Refresh*. Under **Services**, right-click
   **TLADe Feed** → *Add Service*. Paste your API key in **ApiKey** (leave it empty
   for the free levels) and press OK. The *Experts* tab of the Toolbox says
   `TLADe Feed: started …`, then `SPX levels updated`.
4. Open a US 500 or US 100 chart and drag **TLADe Levels** onto it from
   *Navigator → Indicators → TLADe*. The line at the bottom-left of the chart says
   which session the levels come from, live or free, and the scale used.

## If the levels do not arrive

The service says what is missing, in the *Experts* tab:

- `allow https://… in Tools > Options > Expert Advisors > Allow WebRequest` —
  step 2 is missing, or MetaTrader did not keep the address.
- `this MetaTrader cannot reach TLADe (…). Allow DLL imports for the service …` —
  on some MetaTrader 5 builds WebRequest cannot connect to our server (we met it on
  build 6332). Stop the service, open its *Properties*, tick **Allow DLL imports**
  and start it again. The service then uses Windows' own internet library
  (`wininet.dll`, the one Windows itself uses), and the log says `through Windows`.
  The DLL is used only in that case: while WebRequest works, the service never calls it.

## Settings of TLADe Levels

| Setting | What it does |
|---|---|
| Index | From the symbol name (default), or SPX / NDX by hand |
| Scale | Auto, the cash index, or the future: how your CFD is priced |
| Fine offset | Points added to every level, for what is left between your broker's price and the index |
| Walls | How many GEX walls, the heaviest, half above and half below the price (default 10). CW 1 / PW 1 are always drawn |
| TLADe look | The terminal's dark chart and candles; your own colours come back when the indicator is removed |
| Make room | Free room after the last candle for the masses and the prices |
| Show profile / Profile width / Highlight | The GEX profile, one bar per strike behind the candles; the bars of the walls drawn in full colour |
| Show mass | The mass of each wall after the last candle: `305.4M wall`, `1.11B magnet` |
| Colours | One per level, the terminal's by default |

## How the levels are placed

The levels are published on the futures (ES for the US 500, NQ for the US 100). A
CFD on the cash index trades about one spread (ES−SPX, NQ−NDX) below the future,
so the indicator subtracts the spread published with the levels; a CFD on the
future gets them as they are. Whatever is left goes in **Fine offset** (on IG, on
26/11/2026: about 1 point on the US 500 and 2 on the US Tech 100).

Walls are numbered as in the terminal: **1** is the strike TLADe published as
CW 1 / PW 1; the others follow by net GEX, the largest first, from 2. The mass is
the total GEX of the strike; *magnet* means calls and puts are balanced there.

## Versions

- TLADe Levels 1.31, TLADe Feed 1.11 — first published version (26/11/2026).

MIT licence, as the rest of this repository.
