# The manager's office

The manager's career beyond the matches: the board's confidence, the sack and job offers, press conferences, one-on-one
talks with players and the youth academy. Rules live in `Ebm.Domain/Office` and `Ebm.Domain/Development/Academy.cs`;
`OfficeService` and `AcademyService` (Ebm.Services/Office) run them every calendar day of a career.

## 1. Board confidence

`Career.BoardConfidence` runs from 0 to 100 and starts at 60 (`BoardRules.StartConfidence`) at every new club.

| When | Change (`BoardRules`) |
|---|---|
| Each game | Win +1 (+3 against a club 10+ reputation above). Loss −1 (−2 against a club 10+ below, nothing against a club 10+ above), −1 more for losing by 20+. Big games (play-offs, finals, cups, international) count ×1.5. |
| Each Monday | In weeks the club played, after five league games: +1 at or above the target position, 0 up to two places below it, −1 three to five below, −2 further below. On the first Monday of the month also −1 if over the wage budget, −1 if in debt. |
| Each press answer | The answer's board effect (§4). |
| Season end | League objective met +12 / missed −20; title +8; finances +4 / −6; youth minutes +3 / −3. The new season starts from `max(35, (c + 60) / 2)`. |

The target position follows the board's expectation for the club (`BoardRules.TargetPosition`): title 1st, promotion the
promotion places, play-offs the play-off cut (a quarter of the table without play-offs), mid-table the top two thirds,
survival the places above the relegation zone.

**Objectives** shown in the office: the league target, the wage budget, and playing young players — 400 league minutes
(`YouthMinutesTarget`) for players aged 21 or under.

**The sack.** After six games in charge (`GraceGames`), confidence at 10 or below (`SackThreshold`) ends the job. The
manager loses 6 reputation and receives up to three offers (§3). While sacked the calendar does not advance
(`CalendarStop.Sacked`). At the season review the board is less patient: confidence at 20 or below after the
season's verdict ends the job too. Below 30 (`WarningConfidence`) the inbox warns that the board is losing patience.
`OfficeOptions.BoardCanSack` turns the sack off (the integration tests that play whole seasons use it).

## 2. Manager reputation

`Career.ManagerReputation` (0–100) starts at the club's reputation minus 10 (at least 20). It moves with the season's
outcome (`BoardRules.ReputationChange`: objective met +3, missed −4, title +6, +2 more for meeting it at a club bigger
than the manager's name), with the sack (−6) and with press answers.

## 3. Job offers

A `JobOffer` is open for 14 days (`OfferDays`). Offers come:

- **after the sack**: up to three clubs with reputation between the manager's reputation − 25 and − 3 (the six lowest
  clubs if fewer than two qualify);
- **when things go well**: on the first day of a month with confidence 70+, a 12 % chance (`MonthlyApproachChance`) of
  one approach from a bigger club, at most 8 reputation above the manager's.

Accepting moves the career to the new club (`Career.JoinClub`): confidence back to 60, academy back to Standard,
other offers declined. The inbox shows a card for open offers.

## 4. Press conferences

On match day the press is waiting before the game (`PressMoment.PreMatch`) and after it (`PostMatch`).
`PressRules.Questions` asks at most two questions from the situation: the opponent, a derby (same city), a big game,
a winning or losing streak (3+), the manager's job (confidence below 30), an unhappy player, the result (win, loss,
heavy loss by 20+).

Every answer has a tone and a `PressEffect` (team morale, one player's morale, the opponent's morale, board confidence,
reputation), shown on the button before choosing. Examples: praising the opponent calms them; promising a win fires the
team up but hurts confidence if you lose; blaming the referees is only offered after a free-throw gap of 10+ and costs
reputation. Players with a high work rate shrug off criticism (`PressRules.PlayerShare`).

Each topic is answered once per press conference (`PressAnswer`). The inbox shows a card while questions are waiting.

## 5. One-on-one talks

From the dressing room, once every 14 days per player (`TalkRules.CooldownDays`):

| Talk | Works when |
|---|---|
| Praise | He is in form; empty praise for a player out of form backfires. |
| Reassure | His morale is low (below 45). |
| Demand more | His work rate is 65+; others sulk. |
| Promise minutes | He expects more: choose 12–32 minutes a game, at least 4 above what he plays now. A big lift now. |

**Promises** are reviewed 28 days later (`PromiseDays`): kept when he played at least 85 % of the promised minutes per
club game since the talk (+3 morale), broken otherwise (−10 for him, −1 for the squad). A promise with no club game in
the period counts as kept. Each broken promise makes the next one less believable. Open promises are listed in the
office and the inbox reminds you a week before they fall due.

## 6. Youth academy

The academy screen shows the youth squad and the young first-team players (22 or under).

### 6.1 Academy level

| Level | Monthly cost | Yearly intake | Potential | Youth growth |
|---|---|---|---|---|
| Basic | nothing | one prospect | −4 | ×0.9 |
| Standard | 4,000 € × club reputation / 10 | normal | — | ×1.0 |
| Elite | 15,000 € × club reputation / 10 | one more prospect | +6 | ×1.15 |

The cost is booked on the last day of each month (`FinanceCategory.YouthAcademy`). AI clubs keep the Standard level.

### 6.2 Mentors

A veteran of 27 or more mentors a player of 22 or under at the same club. The young player grows faster:
×(1.04 + 0.16 × average of the mentor's leadership and work rate / 100), up to ×1.2. One protégé per mentor; the
mentorship ends when either player leaves the club.

### 6.3 Promote and send down

Promoting puts a youth player on the first-team bench (within the squad limit); sending down returns a first-team
player of 21 or under to the youth team.

### 6.4 The youth cup

Every 15 April the academy plays the national youth cup against the academies of the seven biggest clubs in its
country. Strength is the average of the five best youth players (gaps count as 30) plus 3 per academy level; the place
comes from a seeded draw. The two best youth players on the day gain attribute points (3 for the winners, 2 otherwise). A news
story reports the result.
