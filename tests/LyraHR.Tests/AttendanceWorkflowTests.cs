using LyraHR;
using Xunit;

namespace LyraHR.Tests;

public sealed class AttendanceWorkflowTests
{
    private static readonly DateTime Day = new(2026, 11, 28);

    private static AttendanceEvent Event(long id, DateTime at, string type, long employeeId = 7) => new()
    {
        Id = id,
        EmployeeId = employeeId,
        EmployeeNumber = employeeId.ToString(),
        EmployeeName = "کارمند آزمایشی",
        EventType = type,
        Timestamp = at,
        Source = "تست"
    };

    [Fact]
    public void EntryWithoutExit_IsPending_AndDoesNotCountAsWork()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");

        var pending = AttendanceWorkflow.GetOpenEntries(new[] { entry });
        var result = AttendanceWorkflow.CalculateWork(new[] { entry });

        Assert.Single(pending);
        Assert.Equal(entry.Id, pending[0].Id);
        Assert.Equal(TimeSpan.Zero, result.CompletedWork);
        Assert.Equal(0, result.WorkDays);
        Assert.Equal(1, result.IncompleteEntries);
    }

    [Fact]
    public void CompletedEntryAndExit_CountOnlyTheActualInterval()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");
        var exit = Event(2, Day.AddHours(23), "خروج");

        var result = AttendanceWorkflow.CalculateWork(new[] { entry, exit });

        Assert.Equal(TimeSpan.FromHours(6), result.CompletedWork);
        Assert.Equal(1, result.WorkDays);
        Assert.Equal(0, result.IncompleteEntries);
        Assert.Empty(AttendanceWorkflow.GetOpenEntries(new[] { entry, exit }));
    }

    [Fact]
    public void AutomaticCheckoutAt23_IsBackdatedToThatDayEvenWhenProcessedAtMidnight()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { entry },
            enabled: true,
            checkoutTime: TimeSpan.FromHours(23),
            now: Day.AddDays(1),
            enabledSince: Day.AddDays(-1));

        var candidate = Assert.Single(candidates);
        Assert.Equal(Day.AddHours(23), candidate.ExitAt);
        Assert.True(AttendanceWorkflow.IsValidManualExit(entry, candidate.ExitAt));
    }

    [Fact]
    public void AutomaticCheckout_AtTheConfiguredMinute_IsDueImmediately()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { entry }, true, TimeSpan.FromHours(23), Day.AddHours(23), Day.AddDays(-1));

        var candidate = Assert.Single(candidates);
        Assert.Equal(Day.AddHours(23), candidate.ExitAt);
    }

    [Fact]
    public void ExistingExit_PreventsAutomaticCheckoutAndDuplicateClosure()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");
        var exit = Event(2, Day.AddHours(21), "خروج");

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { entry, exit }, true, TimeSpan.FromHours(23), Day.AddDays(1), Day.AddDays(-1));

        Assert.Empty(candidates);
    }

    [Fact]
    public void AutomaticCheckout_HandlesSeveralEmployeesAndDatesIndependently()
    {
        var firstEmployee = Event(1, Day.AddHours(17), "ورود", employeeId: 7);
        var secondEmployee = Event(2, Day.AddHours(18), "ورود", employeeId: 8);
        var priorDayEmployee = Event(3, Day.AddDays(-1).AddHours(17), "ورود", employeeId: 9);
        var priorDayExit = Event(4, Day.AddDays(-1).AddHours(20), "خروج", employeeId: 9);

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { firstEmployee, secondEmployee, priorDayEmployee, priorDayExit },
            true,
            TimeSpan.FromHours(23),
            Day.AddDays(1),
            Day.AddDays(-2));

        Assert.Equal(2, candidates.Count);
        Assert.Contains(candidates, x => x.Entry.EmployeeId == 7 && x.ExitAt == Day.AddHours(23));
        Assert.Contains(candidates, x => x.Entry.EmployeeId == 8 && x.ExitAt == Day.AddHours(23));
        Assert.DoesNotContain(candidates, x => x.Entry.EmployeeId == 9);
    }

    [Fact]
    public void AutomaticCheckout_DoesNotRunBeforeConfiguredTime()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { entry }, true, TimeSpan.FromHours(23), Day.AddHours(22).AddMinutes(59), Day.AddDays(-1));

        Assert.Empty(candidates);
    }

    [Fact]
    public void AutomaticCheckout_DoesNotRunWhenDisabled()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { entry }, false, TimeSpan.FromHours(23), Day.AddDays(1), Day.AddDays(-1));

        Assert.Empty(candidates);
    }

    [Fact]
    public void EntryAfterConfiguredCheckoutTime_IsNotGivenAnEarlierExit()
    {
        var entry = Event(1, Day.AddHours(23).AddMinutes(30), "ورود");

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { entry }, true, TimeSpan.FromHours(23), Day.AddDays(1), Day.AddDays(-1));

        Assert.Empty(candidates);
        Assert.Single(AttendanceWorkflow.GetOpenEntries(new[] { entry }));
    }

    [Fact]
    public void EnablingAutomaticCheckout_DoesNotRetroactivelyCloseOlderEntries()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");

        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            new[] { entry }, true, TimeSpan.FromHours(23), Day.AddDays(1), Day.AddDays(1));

        Assert.Empty(candidates);
    }

    [Fact]
    public void NewDayEntry_DoesNotCloseOrReplaceYesterdayOpenEntry()
    {
        var yesterdayEntry = Event(1, Day.AddHours(17), "ورود");
        var todayEntry = Event(2, Day.AddDays(1).AddHours(8), "ورود");

        var pending = AttendanceWorkflow.GetOpenEntries(new[] { yesterdayEntry, todayEntry });
        var result = AttendanceWorkflow.CalculateWork(new[] { yesterdayEntry, todayEntry });

        Assert.Equal(2, pending.Count);
        Assert.Equal(TimeSpan.Zero, result.CompletedWork);
        Assert.Equal(2, result.IncompleteEntries);
        Assert.Equal("ورود", AttendanceWorkflow.NextEventType(lastEventTypeForDay: ""));
    }

    [Fact]
    public void ManualExitMustBeLaterThanEntryAndOnTheSameDay()
    {
        var entry = Event(1, Day.AddHours(17), "ورود");

        Assert.True(AttendanceWorkflow.IsValidManualExit(entry, Day.AddHours(20)));
        Assert.False(AttendanceWorkflow.IsValidManualExit(entry, Day.AddHours(16)));
        Assert.False(AttendanceWorkflow.IsValidManualExit(entry, Day.AddDays(1).AddHours(8)));
    }

    [Theory]
    [InlineData("23:00", 23, 0)]
    [InlineData("۰۷:۳۰", 7, 30)]
    [InlineData("٢١:١٥", 21, 15)]
    public void ClockTimeParser_AcceptsPersianAndArabicDigits(string value, int hours, int minutes)
    {
        Assert.True(AttendanceWorkflow.TryParseClockTime(value, out var time));
        Assert.Equal(new TimeSpan(hours, minutes, 0), time);
    }

    [Theory]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("abc")]
    [InlineData("")]
    public void ClockTimeParser_RejectsInvalidTimes(string value)
    {
        Assert.False(AttendanceWorkflow.TryParseClockTime(value, out _));
    }

    [Fact]
    public void DuplicateEntry_IsReportedAsIncompleteButOnlyCompletedPairIsCounted()
    {
        var firstEntry = Event(1, Day.AddHours(8), "ورود");
        var secondEntry = Event(2, Day.AddHours(9), "ورود");
        var exit = Event(3, Day.AddHours(17), "خروج");

        var result = AttendanceWorkflow.CalculateWork(new[] { firstEntry, secondEntry, exit });

        Assert.Equal(TimeSpan.FromHours(8), result.CompletedWork);
        Assert.Equal(1, result.IncompleteEntries);
        Assert.Empty(AttendanceWorkflow.GetOpenEntries(new[] { firstEntry, secondEntry, exit }));
    }
}
