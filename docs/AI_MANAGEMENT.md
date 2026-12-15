# AI club management

Step 13. Every club except the career club (`Career.ClubId`) runs itself; with *Assistant manages* (`Career.AssistantManages`, Step 14) the career club too, and its matches are played by the calendar. Pure decision rules live in
`Ebm.Domain.Management` (`LineupPlanner`, `TacticPlanner`, `SeasonObjectives`, `ClubFinances`, `RenewalPolicy`,
`PlayerGenerator`); `IClubManagementService` (Services) applies them; the career calendar (`CareerService.AdvanceDayAsync`,
docs/SEASON_LIFECYCLE.md) decides when. Recruitment itself is the Step 08 `ClubRecruiter` (docs/TRANSFERS.md §6).

## 1. When the AI acts

| When | What |
|---|---|
| Career start | Board objectives for the season; AI tactics and training plans for every AI club |
| Before each game day's matches | Squad roles of every AI club that plays that day (saved only when they change) |
| End of every game day | Salaries due that day; month-end income (one transaction with the date change) |
| Last day of a season, 14 days before a season (every AI club); any Monday an AI club is short of players (those clubs only, Step 24) | Transfer window: free-agent replenishment, `RunAiTransferWindowAsync`, releases above the squad limit, emergency signings, AI tactics re-planned |
| Mondays | Dressing room: morale and relationships of every club that played that week (docs/CHEMISTRY.md §3–4); training plans (`TrainingPlanner`, docs/DEVELOPMENT.md §6; injured players handled as in docs/INJURIES.md §5) |
| Last day of each month | Contract renewals |
| Career start, Mondays | Staff market topped up, missing staff of every role hired from the market (docs/STAFF.md §6) |
| Next season | Head coaches of AI clubs that missed their objectives dismissed and replaced (docs/STAFF.md §6); board objectives for the new season |

"Short of players" = first team below `SquadRules.MinPlayers` (10), fewer than five available players, or fewer than 10
players once those expected back from injury in more than 28 days are left out (docs/INJURIES.md §5).

## 2. Starting lineups and rotation (`LineupPlanner`)

* Unavailable players are left out; doubtful players count 5 points lower; youth players keep their role.
* Starters: repeatedly the best remaining (player, position) pair by effective rating, one per position.
* Rotation: the next 4 by overall, in that order. Bench: up to the 12-player matchday squad. Everyone else: inactive.
* Squad balance (Step 26, docs/CHEMISTRY.md §7): an unhappy player (morale ≤ 30) counts 4 points higher for the rotation and bench order, and 4 points weaker when a squad over the limit is trimmed.

## 3. Tactics (`TacticPlanner`)

Over the 9 best players: mean category ratings. A category at least 2 above the squad's mean picks the system
(highest wins): Shooting → *Five out* / perimeter focus / spacing 4; Finishing → *Post oriented* / inside focus;
Playmaking → *Pick and roll* / P&R frequency 4; Physical → *Transition* / tempo 4; otherwise *Motion offense*.
Defence: strong defence with athletic players → man-to-man, intensity and ball pressure 4; weak defence with good
rebounders → 2-3 zone; else man-to-man. Roles: `TacticalRoles.Suggest`; the three best get shot priority 4. Saved as
the club's tactic "AI plan" and selected.

Game management (Step 27): *Coach adjusts* on (the engine's coach builds a game plan against each opponent and adjusts
during the match, docs/TACTICS.md §7.3), two-for-ones at the end of quarters, and the rotation by depth: bench (players
6–9) within 4 overall points of the starters → *Deep*, 12 or more below → *Tight*, else *Standard*.

Head coach (Step 28, docs/STAFF.md §5): when no category picks a system, his preferred offense and defense are played;
*Attacking* raises tempo and spacing to 4, *Defensive* intensity and ball pressure to 4, *Youth development* plays a
*Deep* rotation, *Disciplinarian* a *Tight* one and protects players in foul trouble.

## 4. Contracts

* Renewals (`RenewalPolicy`, checked on the last day of each month): players among the club's best 12 by overall, aged
  ≤ 33, whose contract ends within 150 days. Length 3 years (< 27), 2 (< 31), else 1. Offer: the current salary; if
  the player rejects it, a second offer at his asking salary in the same talks (Step 34). A counter-offer (or the
  second offer) is accepted up to 1.5× the current salary if the wage bill stays within the wage budget and it is at
  most one year longer (Step 25: it may carry the promises and release clause the player insists on; each attempt is
  a round of talks, docs/CONTRACTS.md §4.7). Before Step 34 only 15% of expiring contracts were renewed on the
  real-leagues dataset (190 of 1,262 at the end of 2026-27, 517 talks broken off after a repeated current-salary
  offer), so most squads went to the free-agent market on 1 July.
* Emergency squad filling (`FillSquadsAsync`): a free agent's demands are read once per club and window (Step 34),
  in batches of 100; on the real-leagues off-season, 51 emergency signings took 54 s instead of 183 s.
* Expiries: contracts end on their date (`ProcessContractDatesAsync`); the player becomes a free agent.
* Releases: above `SquadRules.MaxPlayers` (18) the weakest players with a single, own contract leave by mutual agreement.

## 5. Finances (`ClubFinances`)

* Salaries are paid on each instalment's due date (`SalaryCalculator.PaymentSchedule`) by the club holding the contract;
  a loaned-out player's parent contract is not paid (the loan club pays its loan contract). Applies to every club.
* Income and running costs (Step 23, docs/FINANCES.md): sponsorship (monthly), ticket sales, arena and travel costs
  on matchdays, prize money. The board sets each season's wage and transfer budgets from the club's revenue and
  balance, so AI clubs that respect them stay solvent; in a window an AI club spends at most its transfer budget left.

## 6. Season objectives (`SeasonObjectives`)

* Set per league competition by reputation rank: 1st → *Win title* (or *Win promotion* where the competition promotes),
  within the promotion places → *Win promotion*, within the playoff places → *Reach playoffs*, the bottom
  (relegation places + 1) → *Avoid relegation*, else *Mid-table*. Stored as `Club.BoardExpectation` (the user's club too).
* Judged in the season review: title = champion; promotion = promoted; playoffs = finished in a playoff place (top quarter
  without playoffs); mid-table = top two thirds and not relegated; avoid relegation = not relegated. No consequence yet
  (board confidence comes with Step 27).

## 7. Free agents and recruitment

* `RunAiTransferWindowAsync` (Step 08): AI clubs list their surplus, then shop (free agents and other AI clubs' surplus)
  to reach 13 players and cover positions, within wage budget and cash.
* Replenishment (`PlayerGenerator`, before each window): the market keeps 2 free agents per club; missing ones are
  created as fictional players aged 18–23, quality 38–60, nationality of a random club, names recombined from existing
  players of that nationality (data, not code). Stand-in for youth intake (later step).
* Emergency signings: a club still below 10 players after a window (long-term injured players not counted, at most 18
  in the squad) signs the best free agents it may register (the foreign and non-EU limits of its competitions,
  docs/ROSTER_RULES.md §4) whose salary fits both its balance (for a year) and the wage budget left
  (budget minus running salaries; loaned-out players excluded). When none fits and the club is below the squad minimum,
  it signs the cheapest free agent even into debt, so it can always field a team (Step 34: requiring the balance left
  clubs in debt with 6-7 players, and the second season of `MilestoneTwoTests` had 76 forfeits); injury cover above the
  minimum is signed only within the balance and the wage budget (since 2026-11-18: ignoring the budget put 27 of 138
  real-leagues clubs in debt in the second season of `MilestoneTwoTests`).
  Step 25: the club reads the player's demands without a round and meets them (`ContractNegotiator.Meet`); players who
  broke off talks with it are skipped.

## 8. Simulation results

`CareerSimulationTests.Three_seasons_run_without_user_intervention` plays three seasons of the sample world (14 clubs)
with the user's matches played instantly. Typical run:

| Season | Days | Transfers | Renewals | Players created | Salaries paid | Income |
|---|---|---|---|---|---|---|
| 2026-27 | 117 | 0 | 0 | 0 | € 14.5 M | € 19.4 M |
| 2027-28 | 365 | 38 | 26 | 34 | € 44.1 M | € 58.3 M |
| 2028-29 | 368 | 52 | 24 | 0 | € 42.8 M | € 58.3 M |

(The first season runs from career start to the end of the playoffs, about four months with the sample schedule.)
Checked every season: no forfeits; every AI club has 10–18 players, five starters and the "AI plan" tactic; no AI club
balance below zero; at most 6 moves per club. Over the three seasons the three strongest squads of each league finished
2.6th on average, the others 5.2th. About half the clubs meet their objectives.

## 9. Known weaknesses

* Turnover grows over long careers (six-season run: 34 → 76 moves per season) as players age without youth intake or retirement.
* A user's club that nobody manages loses its players as contracts expire (found by the six-season run): use the assistant.
* Without youth intake or retirement, players only age; generated free agents keep the market supplied.
* Revenues are modelled (docs/FINANCES.md); the first season's sponsorship is sized to fund each club's dataset wage budget.
* The AI does not use loans, release clauses or bids for the user's players, and does not react to injuries beyond
  match-day roles (injuries arrive with Step 22).
* Tactics are re-planned only at transfer windows, not per opponent.
