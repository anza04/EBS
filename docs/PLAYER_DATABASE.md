# Player Database (Step 16)

How the European world is filled with clubs and players, how data quality is recorded, and what is still missing.
Tests: `RealLeaguesDatasetTests`, `PlayerDataQualityTests`.

> **Note:** the generated European dataset (`data/europe`, and its Italian slice `data/italy`) was removed after Step 26. §1–§6 describe that dataset and stay as the record of the rules still used (real squads,
> stat-based ratings, data status, duplicates, now in `build/dataset_common.py`); the game's full world is §7.

## 1. Coverage

| Part | Coverage | Status |
|---|---|---|
| Countries | 18 league countries + 23 nationalities of foreign players (United States, Latvia, Nigeria, Senegal, Argentina, …) | |
| Clubs, top divisions | 240 real clubs in 17 top divisions (BNXT counts as one: 10 Belgian + 10 Dutch); Serie A checked against the 2026-27 participants | **Unverified**: compiled from 2025-26 knowledge, not checked against the 2026-27 registrations; names without sponsors where the club is commonly known without one |
| Clubs, second divisions and NBL / TDM1 / Promotiedivisie | 272 fictional placeholders named after real cities | **Generated**; same IDs as Step 15 |
| Players | 6,168: 12 generated per club, every country; real squads of all 16 Serie A clubs (216 players, §1.1) | **Generated**, except Serie A (§1.1) |
| Second nationality | 204 US players with an EU passport (count as EU, sporting nationality stays US) | Generated |
| Contracts | 6,168: one per player, start 1 July 2024–2026, end 30 June 2027–2029, salaries share 80 % of the club wage budget | **Generated** |
| Club history | 1,509 past spells (generated: players aged 22+, previous club in their own country; Serie A: previous club of 2025-26 when it is in the dataset, season-level dates) | |
| Free agents | none in the files: the AI keeps two per club from the first game day (docs/AI_MANAGEMENT.md §7) | |

Squads are built to the registration limits of their division (`maxForeignPlayers`, `maxNonEuPlayers`,
`minDomesticPlayers`, docs/ROSTER_RULES.md): foreign players take the best squad places.

### 1.1 Real squads

`build/real-rosters/*.json` holds curated real squads with their sources; the generator uses them instead of the
club's generated players (it still draws and discards those, so no other ID changes). Each file records the as-of
date, the sources and the conflicts found.

Serie A 2026-27 (checked against it.wikipedia.org *Serie A 2026-2027*): Trapani, Brescia, Cremona and Sassari are
replaced by Maxima Roma, BC Roma, Scafati and Verona; clubs are ordered by expected strength.

| Club | As of | Players | Sources | Data status |
|---|---|---|---|---|
| 15 other Serie A clubs | Wikipedia roster dates, 19 Aug – 2 Nov 2026 (in-season arrivals to 5 Nov) | 216 in total with Cantù (11–16 per club) | it.wikipedia.org *<club> 2026-2027* season pages: name, nationalities, role, birth year, height, weight, arrival date and previous club | Profiles **Estimated** (birth date known to the year only, set to 1 July; weight by position when missing); attributes **Estimated** from statistics (see *Stat-based ratings*), club level + role tier for the 16 players without statistics; contracts **Estimated** (arrival dates real, salary from the wage budget, end 30 Jun 2027 assumed) |
| Pallacanestro Cantù | 13 Nov 2026 | 12 current + Christon (left 6 Nov) and Miles (left 13 Nov), so the squad is right on every date from the career start: 12 at the season start, Olisevičius from 13 Oct, Green from 12 Nov | Club player pages (birth date, place, nationality, height, weight, role); it.wikipedia.org *Pallacanestro Cantù 2026-2027* (signings, departures) and *2025-2026* (statistics); FIBA (Okeke's Nigerian nationality); Il Giorno / Sofascore (Udom) | Profiles Verified with source, Christon Unverified (birth date not from a cited source); attributes Estimated from statistics (see *Stat-based ratings*); contracts Estimated: real start/departure dates, salary from the club's wage budget, end 30 Jun 2027 assumed |

Known gaps of the Serie A squads: players who left before the roster date are missing (e.g. Trieste has 9 players at
the season start); Erick Green appears once (Cantù), Venezia as his past spell; sporting nationality is the first
listed one (Petrucelli set to Italy). Real squads carry more foreign players than the game's LBA limit of six: the
real rule caps the 12-man matchday sheet, the game caps the first team, so these clubs show registration errors
(the squad model does not yet distinguish registered from matchday players). Player IDs of real players come from
name and birth year, so a corrected birth date keeps the ID.

**Stat-based ratings.** `build/player-stats/player-stats-per-game.csv` holds the per-game career tables (RealGM,
supplied by the author) of 200 of the 216 Serie A players: every season, team and competition up to the 2026-27 games
played by mid-November. `build/player_ratings.py` turns them into level, potential, reputation and attributes; the
roster files keep the hand estimates (club level + role tier), used as the prior and for the 16 players without
statistics.

| Output | Method |
|---|---|
| Level | Game Score per 40 minutes (shrunk toward replacement level for small samples) × competition strength, 65%; minutes per game × strength, 35%. Scaled to the mean and spread of the hand levels, then blended with the hand level by sample: weight = minutes / (minutes + 400) |
| Competition strength | Relative to Lega A = 1.0: NBA 1.5, EuroLeague 1.35, ACB and EuroCup 1.1, BCL 0.95, NCAA 0.75, Serie A2 0.7, … (`STRENGTH`); cups, pre-season, summer leagues and youth events are not used |
| Seasons | Weighted 2026-27 and 2025-26 1.0, 2024-25 0.55, 2023-24 0.3, 2022-23 0.15, older 0.05, and by minutes |
| Attributes | Shooting (3P%, 3PA rate, FT%, 2P%, FT rate), passing (assists, assist/turnover), steal, block, rebounds and stamina (minutes): position default ± up to 2.5 SD against the same position group (guards, wings, bigs), scaled by the sample weight. Percentages are shrunk toward the league average; a shooting attribute needs 25 three-point or 20 free-throw attempts to replace a hand value. Other attributes keep the hand value or the position default |
| Potential | Level + 2.5 per year below 27 |
| Reputation | Half the hand estimate, half the level on the same scale (20 at 42, 72 at 70) plus up to 8 each for NBA and EuroLeague games |

Players are matched by normalised name (accents, suffixes such as Jr., aliases such as Nico/Niccolò Mannion) and
rejected when the ages in the file do not fit the birth year.

Known conflicts: Erick Green's birth year (player page 1991, announcement 1992; 1991 used). Between 13 Oct and 5 Nov
the real squad has seven foreign players, above the LBA limit of six in the game, so the game warns in that period.

**Sources.** No licensed player database is used; real players come only from curated squads (§1.1). Real clubs come from the
author's knowledge of the 2025-26 leagues and are marked Unverified. Real players can be added by importing files
that cite their sources (§3).

**Import.** Select all four files together in the *Import* tab (`europe-2026-27.json`, `players-…csv`,
`contracts-…csv`, `playerHistory-…csv`) into a new game, not with the Italian sample. About 15 s.

## 2. Data status

Every player (profile and attributes separately), contract and club has a `DataStatus` (`Ebm.Domain.Common`):

| Status | Meaning | Rule |
|---|---|---|
| `Unverified` | Real-world information not checked against a source | Import default; existing rows after the upgrade |
| `Verified` | Checked against the cited source | Requires `source` (player or contract); a verified contract requires its salary |
| `Estimated` | Filled in by the game from partial information | Set automatically when attributes or the salary are missing |
| `Generated` | Fictional | Default of records the game creates (generated free agents, negotiated contracts, transfers) |

The player profile shows the status of profile, attributes and contract, the source, the second nationality, the
club history and the market value (always an estimate: `TransferNegotiator.MarketValue`). The editor edits the
statuses, the source and the second nationality.

**Nationalities.** `NationalityId` is the sporting nationality: it decides domestic and foreign counts.
`SecondNationalityId` is a further citizenship and counts only for EU/EEA status (`Player.HasNationality`).

## 3. Missing information

| Missing | Handling |
|---|---|
| Some or all attributes | Estimated (`AttributeEstimator`): level = average of the known attributes (≥ 3), else from reputation (35 + 0.45 × reputation), plus the position offsets; attributes marked Estimated; the import notes how many |
| Tendencies | Suggested from the attributes (as before) |
| Salary | Estimated from player and club (`ContractNegotiator.AskingSalary`); terms marked Estimated; refused for a verified contract |
| Other contract terms | Defaults (monthly pay, no bonuses, no clause, no options), as before |
| Past clubs outside the database | Not importable: history entries need a club in the database |

Real contract figures are never shown as verified unless the file says so and names a source.

## 4. Identity and duplicates

* IDs are permanent. The generator derives them by UUID v5 from identity (player: name + birth date; real club:
  country + name; contract: player + start), so regenerating keeps them. Re-importing with *Update existing records*
  changes no ID (tested).
* Same player = same first name, last name and birth date, compared without accents and with common
  transliterations (`Đorđević` = `Djordjevic`, `Łukasz` = `Lukasz`): rejected as a duplicate wherever it comes from.
* Same name with birth dates at most 366 days apart: accepted with a *possible duplicate* note (date typing errors
  between sources). The generated files produce none.
* Club history entries of one player may not overlap and are never changed by an update.

## 5. Outstanding gaps

1. Exact birth dates and per-player statistics for the Serie A squads (club or league sites).
2. Real players for the other 496 clubs: add `build/real-rosters/<club>.json` files (format of the Cantù file) or
   import sourced files; the statuses, sources, estimates and duplicate checks are ready.
2. Real clubs of second divisions and of the UK NBL, Belgian TDM1 and Dutch Promotiedivisie.
3. Verify the 240 real clubs against the 2026-27 registrations (promotions/relegations of 2026, renamed clubs).
4. Arenas, founding years, budgets and reputations of real clubs are estimates by division and rank.
5. No youth, staff or national-team data; no player history before the clubs in the database.
6. Performance: matchdays of the 512-club world (about 250 matches each) take noticeably longer than in the Italian sample (§6).

## 6. Performance

Import ≈ 15 s. A club's squad now loads only the club's contracts and spells (`ClubMembership.MembersOfAsync`);
before Step 16 every squad load read every running contract of the database, so a game day without matches took
about 48 s; it now takes under a second. Starting a career takes about 25 s; the career test (20 days, two
matchdays, every league) about 3 minutes.

## 7. Real leagues dataset

`data/real-leagues` (generator `build/generate-real-leagues-dataset.py`, ratings `build/realgm_ratings.py`) is a
standalone dataset of eight real 2026-27 top divisions and their real players. Import its four files together into a
new game (not with the samples). Tests: `RealLeaguesDatasetTests`, and the slow suite plays it (`RealLeaguesCompetitionTests`,
`EuropeanTransferWindowTests`, `MilestoneTwoTests`).

| Division | Clubs | Players under contract |
|---|---|---|
| ABA League (cross-border: SRB, CRO, SLO, MNE, BIH, AUT, SVK, ROU, ARE) | 20 | 338 |
| Liga Endesa | 18 | 274 |
| easyCredit BBL | 18 | 265 |
| Lega Basket Serie A (1 relegation) / Serie A2 (play-off winner promoted) | 16 / 20 | 220 / 263 |
| Basketbol Süper Ligi | 16 | 249 |
| Betclic ÉLITE | 16 | 219 |
| Stoiximan GBL | 14 | 217 |

2,598 players: 2,045 under contract, 553 free agents, 12 generated top-ups. 96 nationalities.

* **Source.** `build/player-stats/europe-profiles.csv` and `europe-stats.csv`, compacted from the author's RealGM export
  (2,630 players: profile, current team, every season's per-game statistics). Refresh with
  `python build/generate-real-leagues-dataset.py --source <export.csv>`.
* **Clubs.** The RealGM 2026-27 league rows fix each division's clubs; `CLUBS` maps RealGM team names to club names.
  Short names, cities, founding years and Serie A reputations of the clubs that were in the former European dataset
  are frozen in `build/real-leagues-clubs.json` (IDs unchanged). Reputation comes from the mean level of the best eight
  players, scaled to those Serie A reputations (half the slope below the weakest Serie A club); wage budget, balance
  and board expectation from reputation (`build/dataset_common.py`). Clubs Unverified.
* **Serie A.** The curated squads of `build/real-rosters` (§1.1), unchanged. RealGM players matched to them (name, birth
  year ±1) are not added again; RealGM players at a Serie A club who are not in the curated squads become free agents.
* **Players.** The current team decides the club. Players at any other team (Israel, Lithuania, NBA, college, youth and
  reserve teams, Pro B, …) are free agents. Profiles are Verified with the RealGM URL as source, or Estimated when the
  birth date comes from the age (1 July), or the height or weight is missing (by position / from height). Sporting
  nationality is the first listed one, the second a further citizenship. RealGM's G, F, GF and FC positions are split
  by height (with a secondary position). Left out: players without nationality or any age, and people over 40
  without a season since 2024-25 (staff listed at a club).
* **Faces.** RealGM does not serve its photos to other applications (HTTP 403), so the images are shipped with the
  dataset: `data/real-leagues/player_faces/<Name>_<RealGM id>.jpg|png`, unpacked by `--faces <folder>` from the
  author's photo exports (`realgm_foto_part*.json`: `{"ok": {file: base64}, "err": {file: reason}}`; only JPEG and PNG
  data is kept). A player whose image is in the folder gets `faceUrl` = `real-leagues/player_faces/<file>` (relative to
  the game's data folder), curated Serie A players through their matched RealGM profile; the others show the
  placeholder (docs/PLAYER_MODEL.md "Face image"). The export's *Photo URL* column is kept in the compact profiles but
  not used. All eight parts: 1,421 of the 1,438 RealGM photos (17 failed downloads: 15 refused, 2 missing), 1,402 dataset players (141 of them curated Serie A).
* **Ratings.** As *Stat-based ratings* (§1.1), over the whole population: the composite score is scaled so the Serie A
  players with curated ratings keep their mean and spread, so these leagues share the curated scale. Small
  samples are blended toward the mean of the player's division (free agents: the 25th percentile). Strength, speed and
  agility move up to ±6 with weight and height against the position's build. Reputation: 20 at level 42, 72 at
  level 70, plus up to 8 each for NBA and EuroLeague games. Attributes Estimated.
* **Contracts** Estimated. Start: 1 July of the first season of the current run at the RealGM team (from 2020 at the
  latest, `Contract.MaxLengthYears`); end 30 June 2027–2029 (2027 from age 32); salary from the club's wage budget by
  level rank. Squads below twelve get generated players at the level of their weakest player.
* **History.** Past seasons at clubs of the dataset (exact RealGM team name), one club per season (most games),
  consecutive seasons merged.

Known gaps: real squads keep their size and nationality mix, so some clubs show registration errors (up to 25 players;
foreign and non-EU limits); RealGM team names that changed sponsor are not linked to the club, so earlier seasons at
such a club are missing from the history and the tenure starts later; 47 players without a birth date or any age are
left out.
