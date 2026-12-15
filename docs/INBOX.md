# Inbox

The career screen's inbox lists what needs a decision at the user's club, with shortcut buttons. Code:
`src/Ebm.Services/Inbox` (`IInboxService`) and `CareerViewModel.Inbox.cs`.

| Item | When | Priority | Shortcuts |
|---|---|---|---|
| Game day | The club plays today (`CareerState.MatchToday`) | High | **Play live** (opens the fixture in the match centre with the club's side managed), **Simulate** (instant), change rotation |
| Injury | An active injury that happened in the last 7 days | High | Let the assistant fix the rotation (`IClubManagementService.PrepareMatchdayAsync`), change rotation (Tactics), medical room |
| Fit again | A player recovered in the last 7 days | Normal | Assistant rotation, change rotation |
| Short of players | Fewer than 8 fit squad players | High | Transfer market, squad |
| Expiring contract | A running player contract ending within 120 days with no renewal signed (Normal within 30 days; mentions a club option) | Normal / Low | Club contracts |
| Unhappy player | Role satisfaction *Unhappy* (Normal when also in conflict) | Normal / Low | Dressing room, tactics |
| Over the wage budget | Wage bill above the budget | Normal | Finances, club contracts |
| Registration deadline | The registration window closes within 7 days (Normal within 2) | Normal / Low | Transfer market |
| Sacked / board warning | The board has sacked you, or its confidence is below 30 (docs/OFFICE.md §1) | High | Office |
| Job offer | Open job offers (docs/OFFICE.md §3) | Normal | Office |
| Press conference | Questions are waiting before or after today's game (docs/OFFICE.md §4) | Normal | Office |
| Finances below target | The year-end balance is projected below the board's financial target or into debt (docs/FINANCES.md §4) | High in debt, else Normal | Finances, transfer market |
| Promise falls due | A promise of minutes is reviewed within 7 days (docs/OFFICE.md §5) | Low | Tactics, dressing room |

Items are sorted by priority, then kind. **✕** dismisses an item for the session; an item comes back only when it
changes (each has a stable key: the injury, the contract, the fixture…). Shortcuts to other screens select the
sidebar tab through `DatabaseEditorViewModel.SelectedScreen` (`Screen` values follow MainWindow.xaml's tab order).
