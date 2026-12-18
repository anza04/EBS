# Season lifecycle and career calendar

Step 12. Code: `Ebm.Services.Careers` (`ICareerService`, `CareerService`), `Ebm.Services.GameClock`,
`Ebm.Domain.Careers.Career`, `Ebm.Domain.Competitions.Engine.SeasonTransition`, `Ebm.Domain.Seasons.SeasonCalendar`.
Screen: *Career* tab (`CareerViewModel`, `Themes/Careers.xaml`).

## 1. The career and the game date

* A game database holds at most one `Career`: manager name, managed club, current season, game date.
* `GameClock.Today` is the date every game service uses (contracts, transfers, squads, profiles). While a career is
  loaded it is the career date; otherwise the date of the injected `TimeProvider` (real date, or a test clock).
* `ICareerService.LoadAsync` sets the clock from the stored career; the desktop app calls it at startup before applying
  contract and transfer dates.
* The career date only moves forward (`Career.MoveTo`).

## 2. Starting a career

`StartAsync(club, manager)`:
1. Takes the earliest season with clubs entered in a league competition that is not finished.
2. The club must be entered in one of its league competitions (`GetClubOptionsAsync` lists them).
3. Generates the regular season of every league competition of that season without a schedule (first round = season start).
4. Sets the date to **7 days before the season start** (preseason), then applies contract and transfer dates.

## 3. A game day (`AdvanceDayAsync`)

On the current date D:
1. Refused while the user's club has an unplayed fixture dated D or earlier (play it live in the match centre or with
   *Play match* = `PlayUserMatchAsync`, instant).
2. Plays every other unplayed fixture of the season's league competitions dated ≤ D, instantly
   (`IMatchService.PlayOrForfeitAsync`: a club that cannot field five players loses 20–0 by forfeit, no box score; if
   neither can, the home club forfeits).
3. Advances every league competition (`ICompetitionService.AdvanceAsync`): playoffs are scheduled when the regular season
   ends, next games and rounds as results come in.
4. Moves the date to D + 1 and applies contract and transfer dates (`ITransferService.ProcessTransferDatesAsync`: loan
   returns, contract expiries and starts).
5. If D is the last day of a season (`Season.EndDate`), the AI transfer window runs (`RunAiTransferWindowAsync`, the
   user's club excluded): offseason recruitment.

With the assistant on (`SetAssistantAsync(true)`, "holiday"), step 1 does not apply: the user's fixtures are played
like the others and the club is AI-managed (docs/AI_MANAGEMENT.md).

`ContinueAsync` repeats game days until the user's club plays today, the season is complete or a day limit (366) is
reached. It is refused once the season is complete.

## 4. Season completion

The season is complete when every scheduled league competition of the career season is `Completed` (regular season and
playoffs played). `GetSeasonReviewAsync` gives each competition's champion, promoted and relegated clubs (from the rules,
`SeasonOutcomeCalculator`) and the user's final position.

## 5. The next season (`StartNextSeasonAsync`)

Only for a complete season:
1. Next season = an existing season starting exactly one year later, else a new one with the same dates one year later
   (`SeasonCalendar.Next`, name `2027-28`).
2. Entries: every competition keeps its clubs, except league competitions of a division: per league,
   `SeasonTransition.NextEntries` removes clubs promoted (to the division above) or relegated (to the division below)
   and adds those coming down and up. Registration rules are checked again (`RegisterClubsAsync`).
3. League competitions are scheduled with the same first-round offset from the season start as the previous season.
4. The career moves on to the new season (`SeasonsPlayed + 1`). The date does not jump: the user continues through the
   offseason (contract expiries on 30 June, the AI window) to the first match.

Each part is its own unit of work; competitions that already have entries or a schedule are skipped, so the call can be
repeated after a failure.

## 6. Histories

Nothing is deleted: fixtures, results, box scores, standings, contracts, transfers and club spells of past seasons stay.
`GetClubHistoryAsync(club)` lists each league season of a club (position, wins, losses, champion/promoted/relegated),
calculated from the stored results. Player history is the club spells (`PlayerClubHistory`), contracts, transfers and
box scores, all kept per season.

## 7. Not in this step

Fitness, morale and injuries do not change (Step 22). Since Step 17 game days also play and advance cups (docs/CUP_FORMATS.md §3). Since Step 18 international competitions qualify their clubs when a career starts and at the start of every next season, and pay their rewards when they end (docs/INTERNATIONAL_COMPETITIONS.md §2). Step 13 added the AI clubs,
salaries and income to the game day (docs/AI_MANAGEMENT.md §1).

## 8. Starting from imported standings

A new career can start part-way through the first season instead of one week before it: on the *Career* screen,
*Start from* offers the bundled templates (`data/templates/standings*.csv`) and *Browse…* reads your own CSV file
with the league tables at a date (`ICareerService.StartAsync` with `StartingStandings`; the file is read by
`IStandingsFileReader` in `Ebm.DataImport`). *Season start* is the normal start.

```csv
date,competition,club,won,lost,pointsFor,pointsAgainst
2027-01-10,Serie A,Aurora Milano,6,0,540,480
2027-01-10,Serie A,Leoni Roma,5,1,530,490
```

* Template: `data/templates/standings.csv` lists every club of the real leagues dataset with a 0-0 record.
* Columns in any order, names case-insensitive; one row per club; every row has the same date (`yyyy-MM-dd`, or
  `dd/MM/yyyy`). Fields are separated by commas, or by semicolons as Excel saves CSV in an Italian locale.
* A league whose clubs are all 0-0 simply starts from scratch on the date, so rows of leagues you do not fill can stay.
  Competition and club are matched by name or short name against the leagues of the season and their entered clubs.
* A league in the file must list every entered club once. Its wins and losses must add up (Σ won = Σ lost) and no
  club may have played more than the regular season's games. The date must lie within the season, and before the
  end of each listed league's regular season (a career cannot start in the playoffs).
* Each club's record is stored on its competition entry (`CompetitionParticipant.Opening*`) and added to the club's
  totals in every regular-season table (`OpeningRecord`, `StandingsCalculator`); a second phase that carries over
  all games (`carryOver: All`) keeps it too. Head-to-head tie-breakers only count games played in the game.
* The round robin is generated as usual, then the rounds the imported games stand for are left out: as many as the
  clubs' usual (most common) number of games played. The remaining rounds keep their numbers and start the day
  after the date, `daysBetweenRounds` apart. Which pairings were already played is not known, so the remaining
  pairings are those of the generated schedule; a club with a game in hand ends with one game fewer.
* Leagues not in the file start from scratch, the day after the date at the earliest.
* The career starts on the date. Cups and international competitions keep their calendar: when the career starts,
  every one of their games dated before the date is played as an AI game (the user's club included), day by day,
  with draws and next rounds made as results come in, so the career opens with nothing left in the past. A cup that
  qualifies from a league table after a round the imported standings already cover is drawn from that table.
* Names that do not match store nothing and start nothing.

## 9. Skipping the roster moves stored in the dataset

A dataset can hold moves dated after the career's first day: the real leagues record in-season signings (a contract
starting in November) and departures (a contract ending then). They happen on their dates like any contract. With
*Skip the roster moves stored in the dataset* on the *Career* screen (`StartAsync(..., skipStoredRosterMoves: true)`),
squads stay as they are on the first day and change only through the game:

* player contracts and club spells starting after the first day and within the season are removed;
* player contracts running on the first day and ending before the season's end (not terminated) run until it instead;
* moves after the season (renewals, next year's signings) are kept.

A player the dataset lists at a club only through a past spell, with no contract, is a free agent from the first day
either way.
