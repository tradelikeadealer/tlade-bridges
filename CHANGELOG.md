# Changelog

There is one published release, tagged `latest`, and it is always the current build.
This file is its history: what changed, and what is known to be open.

Entries are added when a build is published. A bridge or indicator with no entry
has not changed since the one below it.

---

## TLADe Terminal — new, beta

### 1.0.0 — 8 December 2026

**TLADe Terminal** (`bridges/terminal/`) brings the terminal's own view to NinjaTrader 8, ATAS, Quantower, MotiveWave,
Sierra Chart and MetaTrader 5. It installs **next to** the TLADe GEX indicators, under its own name: nothing installed
before changes. It reads the levels with the user's API key (live with Premium, otherwise the publication of three days
ago) and computes the view from the platform's own candles, with the terminal's rules: the GEX column TOT / NET, the
levels the terminal selects for the chart (same Levels and range settings), Zero Gamma, Max Pain, Delta Flip, Vol Bands,
Expected Move, Charm Magnet, the day's high / low, the Analysis column with the reclaim and target stages and their
Hold / Break %, and the H1 displacement lines; breakouts, FVG, session AVWAP, session boxes and PDH / PDL / PWH / PWL
in the settings. Checked against the terminal on archived ES and NQ sessions (levels, Analysis, Hold / Break), and run
on live charts on every platform. Downloads: `TLADe-Terminal-NT8.zip`, `TLADe-Terminal-ATAS.zip`,
`TLADe-Terminal-Quantower.zip`, `TLADeTerminalMW.jar`, `TLADe-Terminal-SierraChart.zip`, `TLADe-Terminal-MT5.zip`
(US 500 / US 100 CFDs). Known differences, all from the platform's candles: see `bridges/terminal/README.md`.

---

## MetaTrader 5 — new, beta

### TLADe Levels 1.31 · TLADe Feed 1.11 — 26 November 2026

**TLADe GEX Levels for MetaTrader 5** (`bridges/mt5/`, download `TLADe-MT5.zip`). For US 500 and
US 100 CFDs, cash or future-based. A service, *TLADe Feed*, downloads the levels every 3 minutes with
the user's API key (free levels, three trading days old, without one); an indicator, *TLADe Levels*,
draws them moved to the CFD's price scale: minus the ES−SPX / NQ−NDX spread published with the levels
on a cash CFD, as they are on a future-based one, plus a fine offset. Call and Put Walls numbered as in
the terminal (1 = the published CW 1 / PW 1, then by net GEX, from the API's `N:` row asked with
`net=1`), Zero Gamma, Max Pain, Delta Flip, EM Globex/RTH, Vol Bands, Charm Magnet, the GEX profile
behind the candles, the mass of each wall after the last candle, the terminal's colours (the chart's
own come back on removal). WebRequest first; Windows' own `wininet.dll` only when WebRequest cannot
reach the API and DLL imports are allowed (met on MetaTrader 5 build 6332). Tested on IG, US 500 and
US Tech 100 cash CFDs.

---

## Sierra Chart — new, beta

### 3.6.1 — 28 October 2026

**TLADe GEX Dashboard for Sierra Chart** (`bridges/sierra/`, download `TLADe-SierraChart.zip`). An
ACSIL port of the ATAS edition 3.6.1 with the TradingView Worldlines H1: GEX walls (nearest above and
below always drawn, flip on two 5-minute closes), Zero Gamma, Max Pain, EM Globex/RTH, Vol Bands,
Delta Flip, Charm Magnet, GEX profile with the terminal's rule, session AVWAPs (Asia 18:00, EU 03:00,
US 09:30 ET, previous day's US, all re-anchored at the 18:00 rollover), Worldlines H1, session boxes,
breakouts M/W/D/H4/H1, previous day/week high/low, confluence zones, level-cross alerts, publication
status with STALE and catch-up fetch. Bar times are converted from the chart's time zone to New York.
Network code, key handling and the status corner come from Alex's study.

**TLADe Quantum Field Ladder by Alex** (`bridges/sierra/alex/`, download
`TLADe-SierraChart-QuantumLadder-Alex.zip`). Alex's community study, published with his permission
and TLADe's corrections: SPY/QQQ divide by the `R:` ratio (band 9–12 / 35–48, else 10 / 40), magnets
read from the `B:` profile row, `R:` stripped from the manual string.

**Both: the API key stays off the chart.** Sierra prints the input values next to the study name;
they included the key, so every screenshot published it. Turned off in both studies.

**Verified:** both build with Sierra's Remote Build, empty compiler response. On ES 5 minutes (a local
intraday file, bars to 27 October): levels identical to the published string of 28/10 EUROPE; the four
session AVWAPs equal to the terminal's rule recomputed on the same bars to the cent (US 7750.09, EU
7746.59, Asia 7744.60, US Prev Day 7730.15); session boxes and breakouts drawn. Not yet seen: a live
feed, SPX/SPY/NDX/QQQ charts, Worldlines on a day with a displacement.

---

## NinjaTrader 8, ATAS, MotiveWave — TLADe GEX Levels

### 3.6.1 — 22 October 2026 (ATAS, ATAS X, TradingView ES and NQ)

**ATAS — labels no longer cover each other.** Two levels a few points apart drew one label over
the other (a subscriber on ATAS X, Mac, 22/10). The line stays at its price; the label box now moves
to the first free slot — below the line, then above, then further out — the same outcome as the
terminal, whose axis labels never overlap. DLLs rebuilt and committed.

**ATAS — the profile bar is the terminal's bar.** The length of a profile bar was |net GEX| over a
fixed user scale ("Profile scale max" 10), so two charts of the same chain could show the same wall
with different bars, and none matched the terminal. Now it is the terminal's rule (LWChart
GexProfilePrimitive, the canonical copy): length = |net| / the chain's own max, minimum 2 px,
alpha 0.40 + ratio × 0.45; strikes that are not drawn walls are grey at 40%. "Profile scale max" is
0 = automatic (set a number to force a scale). "Scale wall lines by magnitude" is now off by default:
the terminal draws every level full width and lets the profile bar carry the size.

**TradingView — Worldlines H1, as the terminal draws them.** The AVWAP displacement lines of the
terminal are now in the ES and NQ scripts, a copy of the client engine's rule: a closed H1 that
breaks the previous H1's high or low with the body doing more than the wick, confirmed by the gap
of the third H1; anchor on the latest 5-bar swing pivot within five H1 bars, refined to the chart
bar with the extreme of that hour; AVWAP HLC3 × volume from the anchor (a zero-volume bar weighs 1);
death at the H1 close that violates it, frozen and dashed from there. All alive lines plus the four
most recently dead; width 3/2/1 by intensity (STRONG when the body exceeds EM × √(60/390), EM = EH −
EL of the data string); "H1 <value> active" on the alive ones. Exact on a 5-minute chart, nearest
on 1/2/3/10/15/20/30/60, silent above 1H. Polylines: `max_polylines_count=100`,
`max_bars_back=5000`.

**TradingView — profile transparency.** "Transparency" in the GEX Profile Style group lightens the
profile bars (0 = as before).

**Not changed:** NinjaTrader 8, MotiveWave, Quantower.

**Verified:** ATAS and ATAS X build in Release with zero errors; the Pine scripts compiled and drew
the worldlines on Stefano's chart (ES 5m, 22/10). Label collision not yet seen on a live chart.

### 3.6.0 — 22 October 2026 (NinjaTrader 8, ATAS, ATAS X, MotiveWave, TradingView ES and NQ)

**New — every indicator says which publication its levels come from, and STALE when it is behind.**
A subscriber had two charts of the same instrument showing different Zero Gammas: one chart held
Friday's CLOSE, the other today's OPENING_RANGE, and neither said so. Since 14 October the data
string has carried `T:<date>,<session>,<hh:mm>` as the first row of the profile; no indicator read
it. Now all of them do. The status text reads `levels: 2026-10-21 OPENING_RANGE 10:30 ET`. When
the held publication is older than the one that should exist at the current ET time (ASIA 18:01
the evening before, EUROPE 03:15, PRE_OPEN 08:00, RTH_OPEN 09:30, OPENING_RANGE 10:30, CLOSE
13:00, each with ten minutes of grace) the text turns red and adds `STALE — expected 2026-10-21
OPENING_RANGE` with what to do: on the auto-fetch platforms "auto-fetch is retrying", on
TradingView and on a pasted string "paste the latest string from the terminal". Free (delayed)
data is never flagged: it is three days old by design and already says so. A string without the
marker says "publication unknown". The schedule is a copy of `config/sessionConfig.ts` in the
TLADe repository, once per language, each copy saying so.

**Changed — auto-fetch no longer waits for six fixed slots (NinjaTrader 8, ATAS, ATAS X, MotiveWave).**
The slots (02:05, 08:05, 09:35, 10:35, 13:05, 18:05 ET) had two faults. On NinjaTrader and on the
ATAS Quantum Field Ladder the check ran on each bar, so a chart without a tick in the five-minute
window skipped the slot until the next one. And the 02:05 slot fired before EUROPE is published
(03:15 ET), so no chart saw EUROPE before 08:05. Now a wall-clock timer checks once a minute
whether the held publication is older than the expected one and fetches when it is: five minutes
apart for three tries, then every fifteen. A late publication costs at most four calls in its first
quarter hour and four an hour after that, inside the API limit of 60 calls per hour per key even
with five charts open. The mount fetch is unchanged; free mode fetches once per expected
publication. On ATAS a pasted string still owns the chart: no fetch runs behind it.

Holidays are not modelled: on a US holiday with no publication the indicators report STALE, which
is true.

**Not in this release:** Quantower (community indicator by Dogan Cile) keeps its own refresh
schedule — its DLL cannot be rebuilt here (no Quantower SDK on the build machine) and sources are
never shipped ahead of the DLL. The TradingView Quantum Field Ladder is untouched.

**Verified:** NinjaTrader compiles against 8.1.8.3 with zero errors and zero warnings; ATAS and
ATAS X build in Release with zero errors (the warnings pre-exist); MotiveWave compiles with JDK 26
at `--release 25` (class file 69). Not yet seen on a live chart at the time of writing; ATAS X
cannot be tested here. The Pine scripts are published by hand in the TradingView editor, which
validates them.

### 3.5.4 — 21 October 2026 (NinjaTrader 8 only)

**New — the Call Wall and Put Wall can take your own colours.**
Asked for by a subscriber: the theme pair (red Call Wall, green Put Wall in Wall Street
Classic) could only be swapped for another theme's pair, never chosen. "Custom Call/Put Bar
Color" changed the profile bars and nothing else. In the Colors group there is now
`Wall Color Style` (Theme Colors / Custom) with `Custom Call Wall Color` and `Custom Put Wall
Color` under it. On Custom, the wall lines and their labels take those two colours; the
profile bars, the themes and every other level are untouched. The two colours are saved with
the template and the workspace, the NinjaTrader way (`Serialize.BrushToString`).

The rule behind the colours does not move: a wall is coloured by its nature, never by where
price is. Custom lets you pick which colour each nature gets; a flipped wall is still told by
the thinner line and the ↺ suffix.

**Verified:** compiles against NinjaTrader 8.1.8.3 with zero errors and zero warnings. Not yet
seen on a live chart at the time of publishing.

### 3.5.3 — 14 October 2026 (ATAS only)

**Fixed — the Quantum Field Ladder on ATAS drew nothing at all.**
Since 12 October, 18:01 ET the data string carries `R:`, the index-to-ETF ratio. The Ladder
was the one indicator never taught to read it: after stripping `S:` it tested the remainder
for `L:`, found `R:` there instead, and left the level list empty. No error, no warning, an
empty chart. Measured on the published build: 0 levels on the live string, 39 on the same
string with the `R:` segment removed. Key holders lost it on Monday evening; without a key
the delayed feed had not yet reached a date that carries `R:`, which is why some installs
still worked.

**Fixed — SPX, SPY, NDX and QQQ on the Ladder.**
This closes what 3.5.2 listed as known open. SPX and NDX now subtract the futures-cash
spread — the Ladder was drawing ES and NQ strikes on a cash chart, a whole spread off — and
SPY and QQQ divide by the measured ratio from `R:` instead of the 10 and 40 written into the
code. On 14 October that was 7.5 points of SPY and 26 of QQQ. When no spread is known the
strikes pass through untouched: the spread setting now defaults to 0 instead of 24, because
with a built-in default that guard could never fire and a string without `S:` shifted every
level by an invented number.

**New — a magnet is a verdict that travels, not something the indicator guesses.**
A level where call and put gamma balance is a magnet and is drawn in cyan; a directional one
is a wall and stays magenta. Until now the Ladder called only Zero Gamma a magnet and painted
everything else magenta, which left a Quantum Field with nothing quantum about it. The engine
decides and the answer rides in the profile section as `B:<strikes>,0,0`, three fields like
`T:`. It goes there because the platforms require the string to start with `S:`, and because
every parser skips a profile row whose first field is not a number — a sixth field on the
level row would have landed inside Quantower's magnitude, which splits with a count of five,
and silently zeroed every level.

**New — Zero Gamma is a white line, always drawn.**
It is the pivot of the field, not one level among many, so it is not behind any switch. The
colour is a setting for anyone working on a light background. On ATAS it used to be the grey
`#9ca3af`, the same grey as the vol bands and the structure levels.

**New — the reference levels are lines, and they are off by default.**
Max Pain, Expected Move, vol bands, Delta Flip and Charm Magnet are not field: with the new
"Show system levels as lines" switch on, they draw as lines with the same colours and styles
the GEX Dashboard uses. `EMR` is dropped entirely — it is the WIDTH of the RTH expected move,
not a price, and as a level it put a line at 66 on an ES chart and 360 on an NQ one. "Max
levels" now counts walls, which Max Pain and the vol bands used to eat.

**Also — the log finally says which build is running.**
Both ATAS indicators wrote `CTOR v3.0` while the release was 3.5.2, so a log told us nothing
about what the user actually had installed. It now writes the release version, and the
Ladder's parse line reports the magnet count: `PARSED levels=39 magnets=1`.

**Packaging — the ATAS bundle is assembled from a named list.**
It used to be the whole working folder, zipped. That shipped the real DLL buried under
`bin/Release/net10.0-windows`, a second DLL with the identical filename under `mac/`, the
as-delivered contributor sources in `original/`, a zip inside the zip — and no instructions,
because `INSTALL.txt` had never been a tracked file. People installed the Mac file or a
pre-3.5.0 source and got a silent blank chart. The zip now has `TLAdeBridgeATAS.dll` and
`INSTALL.txt` at the top, with `mac/`, `python-bridge/` and `source/` beside them.

**Known open.**
The TradingView Quantum Field Ladder still divides by a hardcoded 10 and 40: its own data
string comes from `generateQuantumDataString`, which carries no `R:`, so the fix above does
not reach it. It also receives Zero Gamma with `nodeType=0`, so it paints it as a wall and
the top-N sort by intensity drops it first.

### 3.5.3 — ATAS X (Avalonia, Windows and macOS)

**ATAS X is built from our own sources now, and it is in the CI.**
`TLADe-ATASX.zip` had been uploaded by hand and sat on the 2 September build for six weeks.
Since 12 October the Quantum Field Ladder inside it was drawing nothing, like the classic one,
and nobody could see that the download itself was stale. It is now built on every push, from
the same three source files as the Windows build, with one compile-time constant:

| | ATAS Platform (classic) | ATAS X |
|---|---|---|
| Target | `net10.0-windows` + WPF | `net10.0`, no WPF |
| DLL | `TLAdeBridgeATAS.dll` | `TLAdeBridgeATASX.dll` |
| Colours in settings | `System.Windows.Media.Color` | `System.Drawing.Color` |

Only one thing in the indicators was actually tied to WPF: `AddAlert`, whose two colour
parameters are `System.Windows.Media.Color` in the classic assemblies, a signature that cannot
be expressed on `net10.0`. On ATAS X it is called through reflection — the platform's own
signature is read at runtime and the colours built to match — so the DLL can be produced
without any ATAS X assembly on the build machine. If no signature matches, the alert is logged
and skipped: a missed alert is not worth a dead indicator.

**What ATAS X loses in this build: worldline AVWAP.** It was in the 2 September DLL and not in
this repository — it lived only in the contributor's branch and never came back. The commit
that published that build says of it: "Not verified on macOS worldlines — nobody has said they
tested it there." ATAS X is now at feature parity with Windows, from one set of sources, which
is the only arrangement that does not drift again. Re-adding worldlines is a separate job.

**Verified:** builds clean, carries all three indicator classes, and its assembly references
have the same shape as the hand-built DLL it replaces — ATAS.Indicators and OFT.Rendering, and
no `PresentationCore`. **Not verified in ATAS X itself:** nobody has loaded this file into the
platform. It ships on that basis, deliberately, because the Ladder has been blank since Monday.

**The classic bundle no longer carries a `mac/` folder.** It held a `.dll` with the identical
filename to the Windows one, three directories down, and people copied that one and got an
empty chart with no error. macOS has its own download and its own install folder; the
INSTALL.txt in the classic bundle now says so in the first lines.

---

### 3.5.2 — 13 October 2026

**Fixed — SPY levels were 2.6 points off.**
On a SPY chart the three indicators converted the index price to the ETF by dividing by
10 — a number written into the code. SPX and SPY do not trade at exactly ten to one: on
13 October the real ratio was 10.034, which puts every level about 2.6 points below where
it was being drawn, every wall and every band together. QQQ was already using the measured
ratio from the data string; SPY now does the same.

The ratio travels in the data string as `R:`, immediately after `S:`, for both families:
`R:10.034` on an ES string, `R:41.103` on an NQ one. The same field carries both, so a band
of 9.0–12.0 is enforced before it is applied to SPY — it stops an NQ string loaded while
looking at a SPY chart from dividing by 41. Outside that band the old divisor of 10 is used,
so an older data string keeps working exactly as before.

**To get it:** download the build again. The ratio reaches the indicator on its own through
auto-fetch; with a pasted data string, copy it again from the terminal so it carries `R:`.
Nothing else changes, no setting moves.

**Also in the feed — a session marker.**
The data string and the API now open the profile section with one extra row:
`T:<date>,<session>,<time ET>`, which says which publication the levels come from. The
indicators ignore it: it is not a level and not a profile row, and every parser skips a row
whose first field is not a number. It is there to be read by a human comparing a chart
against the terminal, and by anything that archives the string.

**Known open:** the Quantum Field Ladder (TradingView and ATAS) still divides by 10 for SPY
and 40 for QQQ. Its own data string does not carry `R:` yet, so the fix above does not reach
it; its levels on an ETF chart keep the old offset.

---

## TradingView — TLADe Quantum Field Ladder

### 6.12.0 — 14 October 2026

**Fixed — Zero Gamma was usually not on the chart at all, and wrong when it was.**
The terminal sends Zero Gamma with an intensity of 0, because it has no mass. The Ladder
sorted every level by intensity, descending, and then kept the first `Max Levels / 2` on each
side of price — so Zero Gamma was always last in its queue and was dropped whenever that side
held ten or more levels, which on a normal chain is most sessions. The generator's own comment
described it as "always visible". On the rare chart where it did appear, the Pine took its
colour from the node type and painted it as a **magenta wall labelled WALL**, indistinguishable
from an ordinary level: the pivot the whole method is read against, dressed as something else.

Zero Gamma is now recognised by its `ZG` field, kept outside the `Max Levels` budget entirely,
and drawn **white** — settable, like everywhere else in TLADe — labelled `ZERO GAMMA`. It draws
as a bare line, with no field around it, which is what it is.

**Fixed — SPY and QQQ levels were off by the daily drift of the ETF ratio.**
The Ladder divided by a hardcoded 10 for SPY and 40 for QQQ. Those are the conventional ratios;
the real ones move every day. On 14 October SPX/SPY was 10.033 and NDX/QQQ 41.1 — about 7.5
points of SPY and 26 of QQQ, on exactly the charts where a level either holds or it does not.
It now reads `R:<ratio>` from the data string, as the GEX Dashboard Pine has done since 12
October, and falls back to the old constants when the string carries no `R:`, so an older
payload still renders.

Both halves needed the terminal side too: the Quantum string now carries `R:` after `S:`.
The copy of that generator inside the publishing app carried **no prefix at all** — no spread
either — so a string copied from there left every SPX, SPY, NDX and QQQ level a whole futures
basis away unless someone had typed the override by hand. Brought to parity.

**Note:** this is a TradingView script, so the fix reaches users only once the updated Pine is
published on TradingView. Until then the terminal writes `R:` and older Pine versions ignore it.

---

## NinjaTrader 8 — TLADe local data bridge

This is `TLAdeBridge.cs`, the indicator that feeds your NinjaTrader prices *into* the
terminal. It is not the GEX Levels indicator and is not needed to see levels on a chart.

### 3.5.4 — 14 October 2026

**Fixed — one ticker, one instrument. The receiver now refuses a price that cannot belong.**
The allow-list earlier today stopped the *indicator* from mislabelling a chart, but it only
helps once the new indicator is actually running — and on NinjaTrader that is not something a
user can easily tell: NinjaTrader compiles every script you own into a single assembly, so one
unrelated indicator with an error makes the whole compile fail and leaves the previous build
in place, with nothing on screen to say so. A subscriber followed every update step and still
saw the same flicker.

So the refusal now also lives where it cannot be half-applied: in the Python receiver, which
you restart rather than compile. Each ticker takes its reference from the first price accepted,
and a later price more than 25% away cannot be the same instrument — the S&P does not move 25%
in a session, and two different indices are about four times apart. The impostor is refused
with HTTP 409 and one log line that names both prices and says which chart to look at. The
legitimate feed is unaffected: measured on the real case, ES 7850 accepted, the MNQ price
arriving as `ES` refused, the next ES tick at 7851 accepted.

The same guard covers pushed bars, whose reference falls back to the bars already stored when
no tick has arrived yet — a backfill burst lands before the first tick. And the receiver's own
ticker map had the identical catch-all defect as the indicator's (`"NQ" if "NQ" in s else "ES"`,
so a Gold tick would have been stored as the S&P): it is now the same exact allow-list on the
way in, while the read side still accepts `SPX`/`SPY`/`NDX`/`QQQ` as names for a bucket, since
choosing what to read is harmless and only writing a cash price into a futures bucket is not.

**New — the bridge says which build it is, and the receiver reports it.**
`TLAdeBridge` had no version anywhere. It now prints `[TLAdeBridge] v3.5.4 loaded on <symbol>`
on load, and the version travels with every tick, so `GET /health` answers
`"indicator_version": {"ES": "3.5.4"}` — or `null`, which means a build older than this one.
Nobody has to ask a user what they have installed, and an update that silently did not take is
visible instead of invisible. `/health` also reports `refused_ticks` per ticker.

**Packaging — the superseded copies left the repository, and the exclusion list is gone.**
The repository held, under the exact filenames of the live files: a complete installable ATAS
bundle from 2 September (including a `state_atas.json`), the 13 September NT8 indicator zip
that was withdrawn on 7 October, a 30 August copy of the ATAS dashboard source at 1551 lines
beside the live 2085, three `original/` folders of contributor sources, and the ATAS `mac/`
tree whose DLL has the same name as the Windows one — the exact file a subscriber copied before
losing two days to a chart that drew nothing. None of them were shipped, because the all-in-one
bundle was followed by a hand-written list of folders to delete, which had already fallen
behind twice.

They are now outside the repository. The exclusion list is deleted, since every file under
`bridges/` is current by construction, and in its place the build **refuses to run** if a
folder of superseded copies ever reappears. A list someone must remember to extend is not a
safeguard; a build that stops is.

### 14 October 2026

**Fixed — a chart of the micro Nasdaq published its price as the S&P.**
The instrument was mapped with `Name.StartsWith("NQ") ? "NQ" : "ES"`, so ES was the
catch-all for every instrument that exists. `MasterInstrument.Name` for the micro Nasdaq
is `MNQ`, and `"MNQ".StartsWith("NQ")` is false: an MNQ chart sent the Nasdaq price under
the ticker `ES`. With the bridge also loaded on an ES chart — the documented setup, one
chart per ticker — the terminal received 7850 and 30879 one second apart on a single
ticker. The spot oscillated between two indices, and because the radar window and the
above/below split are derived from the spot on every render, the whole drawing was
re-sliced several times a second. It read as a rendering fault and was not one. Gold, YM,
RTY, any symbol at all did the same thing, with nothing anywhere to say so.

The map is now an exact allow-list — `ES`, `MES`, `NQ`, `MNQ` — and an instrument outside
it publishes **nothing**, with one line in the Output window naming the symbol refused.

**Fixed — two different files called `TLAdeBridge.cs` in the same download.**
The zip was the folder copied wholesale, so it also carried `original/`, whose `TLAdeBridge.cs`
and `tlade_bridge_nt8.py` have the **same filenames** as the live ones. Extract, copy the wrong
one, and you installed the as-delivered contributor build — which until today still published
every instrument as ES. It is assembled from a named list now, like the ATAS bundle, and carries
only the four files the local feed needs. The same copy also shipped the GEX Levels indicator and
a zip of it, which are their own download and have nothing to do with the feed.

**Fixed — `TLADe-AllBridges.zip` shipped two folders of superseded builds.**
Among them `_archive_2026-09-13/ninjatrader/TLADeGexDashboardNT.zip`: the 13 September build that
was **withdrawn on 7 October**. Anyone who took the all-in-one bundle and installed out of an
`_archive_` folder installed an indicator we had already pulled, while the release notes promised
"no irrelevant files". The archives stay in the repository — that is what they are for — and stop
being a download. The exclusion list fails the build if one of those paths is ever renamed,
rather than quietly shipping them again.

Equality, not `StartsWith`, and deliberately narrower than the GEX Levels indicator, which
also accepts SPX/SPY/NDX/QQQ. Two reasons, both measured rather than assumed. NinjaTrader's
own instrument database on a stock install holds six real instruments whose name begins
with `ES` — `ESP35`, `ESPORTS`, `ESRX`, `ESS`, `ESTC3`, `ESV` — every one of which a prefix
test would have published as the S&P; and of 1875 master instruments, none has a space in
its name, so the bare root is what the property always returns and equality cannot miss.
The GEX Levels indicator may take a cash symbol because it *draws*, and owns the spread and
the ETF ratio needed to put a cash level on a futures axis. This bridge sends the raw chart
price: a SPY chart trades near 785 and would arrive labelled `ES`, wrong by a factor of ten,
and QQQ by forty-one. The two must not be "aligned".

Reported by a subscriber who had watched his chart flicker for a day, and who had done
nothing wrong: the README told him to use one chart per ticker, and never said that the
micro contract was not one of them. It says so now.

---

## NinjaTrader 8 — TLADe GEX Levels indicator

### 3.5.1 — 7 October 2026

**Fixed — levels missing on SPY and QQQ charts.**
With ticker auto-detect on, a SPY chart was mapped to ES and a QQQ chart to NQ, so the
levels arrived in futures scale and were drawn hundreds of points away from a cash chart.
They were not absent, they were off-screen — which looked exactly like the indicator doing
nothing. The data family (which feed the levels come from) and the display scale (what the
chart is priced in) are now two separate decisions, and a chart whose scale cannot be
derived draws nothing at all rather than drawing numbers in the wrong scale.

The rule this follows is the one the whole platform follows: levels are either correct or
absent, never silently wrong.

**Fixed — the download was three weeks stale.**
`TLADeGexDashboardNT.zip` is the file the Indicators page in the terminal links to, and it
is the only place to get this indicator. It used to be uploaded by hand, and had not been
rebuilt since 13 September, so fixes published in between never reached anyone through the
normal path. It is now built by CI on every commit, from the source in this repository.

**Known open:** nothing reported against this build at the time of writing.

### 3.5.0 — 13 September 2026

The build this one replaces. Feature set aligned to the TradingView ES indicator: same
level names, colours and line styles, the same wall-flip rule (two consecutive 5-minute
closes beyond the strike), the same breakout rule (closed bars, opposite-bar invalidation),
confluence zones as a percentage of the expected move, and level-cross alerts.
