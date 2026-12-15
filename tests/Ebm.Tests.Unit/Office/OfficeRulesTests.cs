using Ebm.Domain.Careers;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Development;
using Ebm.Domain.Office;
using Ebm.Domain.Players;
using Ebm.Domain.Seasons;

namespace Ebm.Tests.Unit.Office;

/// <summary>The manager's office rules (docs/OFFICE.md): board, press, talks, academy.</summary>
public sealed class OfficeRulesTests
{
    [Fact]
    public void Upsets_move_confidence_most_and_big_games_count_half_again()
    {
        Assert.Equal(1, BoardRules.GameChange(won: true, 5, 50, 50, bigGame: false));
        Assert.Equal(3, BoardRules.GameChange(won: true, 5, 50, 65, bigGame: false));
        Assert.Equal(-1, BoardRules.GameChange(won: false, -5, 50, 50, bigGame: false));
        Assert.Equal(0, BoardRules.GameChange(won: false, -5, 50, 65, bigGame: false));
        Assert.Equal(-2, BoardRules.GameChange(won: false, -5, 65, 50, bigGame: false));
        Assert.Equal(-2, BoardRules.GameChange(won: false, -25, 50, 50, bigGame: false));
        Assert.Equal(-3, BoardRules.GameChange(won: false, -5, 65, 50, bigGame: true));
    }

    [Fact]
    public void The_weekly_review_judges_the_table_only_after_five_games()
    {
        Assert.Equal(0, BoardRules.WeekChange(position: 12, target: 4, gamesPlayed: 3, overWageBudget: false, inDebt: false));
        Assert.Equal(1, BoardRules.WeekChange(3, 4, 10, false, false));
        Assert.Equal(0, BoardRules.WeekChange(6, 4, 10, false, false));
        Assert.Equal(-1, BoardRules.WeekChange(9, 4, 10, false, false));
        Assert.Equal(-4, BoardRules.WeekChange(12, 4, 10, true, true));
    }

    [Fact]
    public void Targets_follow_the_expectation()
    {
        Assert.Equal(1, BoardRules.TargetPosition(BoardExpectation.WinTitle, 16, 8, 0, 2));
        Assert.Equal(8, BoardRules.TargetPosition(BoardExpectation.ReachPlayoffs, 16, 8, 0, 2));
        Assert.Equal(11, BoardRules.TargetPosition(BoardExpectation.MidTable, 16, 8, 0, 2));
        Assert.Equal(14, BoardRules.TargetPosition(BoardExpectation.AvoidRelegation, 16, 8, 0, 2));
        Assert.Equal(2, BoardRules.TargetPosition(BoardExpectation.WinPromotion, 16, 8, 2, 2));
    }

    [Fact]
    public void The_sack_waits_for_the_grace_games()
    {
        Assert.False(BoardRules.ShouldSack(5, BoardRules.GraceGames - 1));
        Assert.True(BoardRules.ShouldSack(BoardRules.SackThreshold, BoardRules.GraceGames));
        Assert.False(BoardRules.ShouldSack(BoardRules.SackThreshold + 1, 30));
    }

    [Fact]
    public void Sacked_managers_get_smaller_clubs_and_successful_ones_bigger_clubs()
    {
        var clubs = Enumerable.Range(1, 30).Select(i => new JobCandidate(ClubId.New(), i * 3)).ToList();
        var byId = clubs.ToDictionary(c => c.ClubId, c => c.Reputation);
        var down = BoardRules.Offers(clubs, managerReputation: 60, currentClubReputation: 60, sacked: true, max: 3, new Random(1));
        Assert.Equal(3, down.Count);
        Assert.All(down, id => Assert.InRange(byId[id], 35, 57));

        var up = BoardRules.Offers(clubs, managerReputation: 70, currentClubReputation: 60, sacked: false, max: 2, new Random(1));
        Assert.Equal(2, up.Count);
        Assert.All(up, id => Assert.InRange(byId[id], 61, 78));
    }

    [Fact]
    public void A_career_joins_a_new_club_with_fresh_confidence_and_a_standard_academy()
    {
        var career = new Career(CareerId.New(), "Coach", ClubId.New(), SeasonId.New(), new DateOnly(2026, 9, 1));
        career.ChangeConfidence(-55);
        career.SetAcademyLevel(AcademyLevel.Elite);
        career.Sack();
        var club = ClubId.New();
        career.JoinClub(club);
        Assert.Equal((club, BoardRules.StartConfidence, false, AcademyLevel.Standard), (career.ClubId, career.BoardConfidence, career.IsSacked, career.AcademyLevel));
    }

    [Fact]
    public void Press_questions_follow_the_situation()
    {
        var pre = PressRules.Questions(new PressContext(PressMoment.PreMatch, "Us", "Them", Derby: true, BigGame: false, null, 0, 0, 60));
        Assert.Equal(PressTopic.Derby, Assert.Single(pre).Topic);

        var atRisk = PressRules.Questions(new PressContext(PressMoment.PreMatch, "Us", "Them", false, false, null, 0, -4, 20) { Unhappy = new PressPlayer(PlayerId.New(), "Moody") });
        Assert.Equal([PressTopic.JobSecurity, PressTopic.LosingStreak], atRisk.Select(q => q.Topic));

        var thrashed = PressRules.Questions(new PressContext(PressMoment.PostMatch, "Us", "Them", false, false, Won: false, -25, -1, 60) { Unhappy = new PressPlayer(PlayerId.New(), "Moody") });
        Assert.Equal([PressTopic.HeavyLoss, PressTopic.UnhappyPlayer], thrashed.Select(q => q.Topic));
        Assert.Throws<DomainValidationException>(() => thrashed[0].Option(PressTone.Blame));
    }

    [Fact]
    public void Blaming_the_referees_needs_a_free_throw_gap()
    {
        var even = PressRules.Questions(new PressContext(PressMoment.PostMatch, "Us", "Them", false, false, false, -5, -1, 60))[0];
        var robbed = PressRules.Questions(new PressContext(PressMoment.PostMatch, "Us", "Them", false, false, false, -5, -1, 60) { FreeThrowGap = 12 })[0];
        Assert.DoesNotContain(even.Options, o => o.Tone == PressTone.Blame);
        Assert.Contains(robbed.Options, o => o.Tone == PressTone.Blame);
    }

    [Fact]
    public void Hard_workers_shrug_off_criticism()
    {
        Assert.Equal(-2, PressRules.PlayerShare(-3, 100));
        Assert.Equal(-4, PressRules.PlayerShare(-3, 0));
        Assert.Equal(3, PressRules.PlayerShare(3, 0));
    }

    [Fact]
    public void Talks_depend_on_form_morale_and_work_rate()
    {
        TalkContext Ctx(int morale = 60, double form = 0, int workRate = 60, int broken = 0) => new("Rossi", morale, form, workRate, 25, 12, broken);
        Assert.Equal(4, TalkRules.Talk(TalkKind.Praise, Ctx(form: 1)).MoraleChange);
        Assert.Equal(-1, TalkRules.Talk(TalkKind.Praise, Ctx(form: -3)).MoraleChange);
        Assert.Equal(5, TalkRules.Talk(TalkKind.Reassure, Ctx(morale: 30)).MoraleChange);
        Assert.Equal(2, TalkRules.Talk(TalkKind.Demand, Ctx(workRate: 80)).MoraleChange);
        Assert.Equal(-6, TalkRules.Talk(TalkKind.Demand, Ctx(workRate: 30)).MoraleChange);
        Assert.Equal(9, TalkRules.Talk(TalkKind.PromiseMinutes, Ctx(morale: 40), 24).MoraleChange);
        Assert.True(TalkRules.Talk(TalkKind.PromiseMinutes, Ctx(morale: 40, broken: 2), 24).MoraleChange < 9);
        Assert.Throws<DomainValidationException>(() => TalkRules.Talk(TalkKind.PromiseMinutes, Ctx(), 12));
        Assert.Equal([18, 24, 28, 32], TalkRules.PromiseChoices(Ctx()));
    }

    [Fact]
    public void A_promise_is_kept_at_85_percent_and_talks_have_a_cooldown()
    {
        Assert.True(TalkRules.Kept(24, 20.4));
        Assert.False(TalkRules.Kept(24, 20));
        var day = new DateOnly(2026, 10, 1);
        Assert.False(TalkRules.CanTalk(day, day.AddDays(TalkRules.CooldownDays - 1)));
        Assert.True(TalkRules.CanTalk(day, day.AddDays(TalkRules.CooldownDays)));
        Assert.True(TalkRules.CanTalk(null, day));
    }

    [Fact]
    public void A_promise_talk_is_reviewed_once()
    {
        var talk = new PlayerTalk(PlayerTalkId.New(), PlayerId.New(), ClubId.New(), new DateOnly(2026, 10, 1), TalkKind.PromiseMinutes, 6, 24);
        Assert.True(talk.IsOpenPromise);
        Assert.Equal(new DateOnly(2026, 10, 29), talk.DueOn);
        talk.Review(kept: false);
        Assert.False(talk.IsOpenPromise);
        Assert.Throws<DomainValidationException>(() => talk.Review(kept: true));
        Assert.Null(new PlayerTalk(PlayerTalkId.New(), PlayerId.New(), ClubId.New(), new DateOnly(2026, 10, 1), TalkKind.Praise, 4).DueOn);
    }

    [Fact]
    public void The_academy_level_trades_money_for_prospects()
    {
        Assert.Equal(0, AcademyRules.MonthlyCost(AcademyLevel.Basic, 70));
        Assert.True(AcademyRules.MonthlyCost(AcademyLevel.Elite, 70) > AcademyRules.MonthlyCost(AcademyLevel.Standard, 70));
        Assert.Equal((1, 2, 3), (AcademyRules.IntakeSize(AcademyLevel.Basic, 2), AcademyRules.IntakeSize(AcademyLevel.Standard, 2), AcademyRules.IntakeSize(AcademyLevel.Elite, 2)));
        Assert.True(AcademyRules.YouthGrowth(AcademyLevel.Elite) > AcademyRules.YouthGrowth(AcademyLevel.Basic));
        Assert.InRange(AcademyRules.MentorGrowth(100, 100), 1.19, 1.21);
        Assert.True(AcademyRules.CanMentor(30, 19));
        Assert.False(AcademyRules.CanMentor(25, 19));
        Assert.Equal(32, AcademyRules.Strength([40, 30], AcademyLevel.Basic)); // best five, gaps filled with 30
        Assert.Equal(38, AcademyRules.Strength([40, 30], AcademyLevel.Elite));
    }

    [Fact]
    public void The_strongest_academy_usually_wins_the_youth_cup()
    {
        var wins = Enumerable.Range(1, 200).Count(seed => AcademyRules.Place(70, [40, 42, 45, 38, 41, 44, 39], new Random(seed)) == 1);
        Assert.True(wins > 190);
        Assert.Throws<DomainValidationException>(() => new Mentorship(MentorshipId.New(), ClubId.New(), PlayerId.New() is var p ? p : default, p, new DateOnly(2026, 1, 1)));
    }
}
