
namespace Mynatime.CLI.Tests;

using Moq;
using Mynatime.Infrastructure;
using Mynatime.CLI.Tests.Resources;
using Mynatime.Client;
using Newtonsoft.Json;
using Spectre.Console;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

public class ActivityAddCommandTests
{
    private MockRepository mocks = new MockRepository(MockBehavior.Strict);
    private IAnsiConsole? _console;
    private IAnsiConsole Console => _console ??= this.mocks.Create<IAnsiConsole>(MockBehavior.Loose).Object;

    public static IEnumerable<object[]> ValidInitialArgument()
    {
        yield return new object[] { "act", "add", };
        yield return new object[] { "Activity", "add", };
        yield return new object[] { "activities", "add", };
    }

    public static IEnumerable<object[]> InvalidInitialArgument()
    {
        yield return new object[] { "act", "cet", };
        yield return new object[] { "category", "activity", };
        yield return new object[] { "activities", };
        yield return new object[] { "categories", };
    }
 
    [Theory, MemberData(nameof(ValidInitialArgument))]
    public void MatchArg_Yes(string arg0, string arg1)
    {
        var app = GetAppMock();
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.MatchArg(arg0);
        Assert.True(result);
        result = target.ParseArgs(app.Object, new string[] { arg0, arg1, }, out int consumedArgs, out Command? command);
        Assert.True(result);
    }

    [Theory, MemberData(nameof(InvalidInitialArgument))]
    public void MatchArg_No(params string[] args)
    {
        var app = GetAppMock();
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.False(result);
    }

    [Fact]
    public async Task MatchAndRun_Date_Duration_Category_Okay()
    {
        var args = new string[] { "act", "add", "2022-09-18", "2.5", "proj1", };
        var app = GetAppMock(withProfile: true);
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 0, 0, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);

        await target.Run();
        var item = Assert.Single(app.Object.CurrentProfile?.Transaction.Items);
        Assert.Equal("{\"ObjectType\":\"Mynatime.Client.NewActivityItemPage\",\"TimeCreatedUtc\":\"2022-09-21T11:36:42Z\",\"FormData\":\"create%5Buser%5D=&create%5Btask%5D=1001&create%5BdateStart%5D=18%2F09%2F2022&create%5BdateEnd%5D=&create%5BinAt%5D=&create%5BoutAt%5D=&create%5Bduration%5D=2.5&create%5Bcomment%5D=&submitAdvanced=\"}", item.Element.ToString(Formatting.None));
        app.Verify(x => x.PersistProfile(It.IsAny<MynatimeProfile>()), Times.Once);
    }

    [Theory]
    [InlineData("proj1 2024-04-01 2024-05-01 2024-07-14 7.3 -m Holiday", 3)]
    [InlineData("2024-04-01 2024-05-01 7,3 proj1 --message Holiday", 2)]
    public async Task MatchAndRun_MultipleDates_AddsOneActivityPerDate(string arguments, int count)
    {
        var app = GetAppMock(withProfile: true);
        var profile = app.Object.CurrentProfile!;
        var target = new ActivityAddCommand(app.Object, GetClientMock().Object, this.Console);
        var args = ("act add " + arguments).Split(' ');
        Assert.True(target.ParseArgs(app.Object, args, out var consumed, out _));
        Assert.Equal(args.Length, consumed);
        Assert.Null(target.EndTimeLocal);

        await target.Run();

        var pages = profile.Transaction!.Items
            .Select(item => (NewActivityItemPage)MynatimeProfileTransactionManager.Default.GetInstanceOf(item))
            .ToList();
        var dates = new[] { new DateTime(2024, 4, 1), new DateTime(2024, 5, 1), new DateTime(2024, 7, 14) };
        Assert.Equal(dates.Take(count), pages.Select(page => page.DateStart!.Value));
        Assert.All(pages, page =>
        {
            Assert.Equal("1001", page.ActivityId);
            Assert.Equal("7.3", page.Duration);
            Assert.Equal("Holiday", page.Comment);
            Assert.Null(page.DateEnd);
            Assert.Null(page.InAt);
            Assert.Null(page.OutAt);
        });
        app.Verify(x => x.PersistProfile(profile), Times.Once);
    }

    [Theory]
    [InlineData("proj1 2024-04-01 2024-05-01")]
    [InlineData("2024-04-01 2024-04-31 2024-05-01 7.3")]
    [InlineData("proj1 2024-04-01 2024-05-01 7.3 2024-02-30")]
    [InlineData("proj1 2024-04-01 2024-05-01 0830 7.3")]
    [InlineData("proj1 2024-04-01 2024-05-01 7.3 1.5")]
    [InlineData("2024-04-01 2024-05-01 7.3 1.5")]
    [InlineData("proj1 2024-04-01 2024-05-01 0")]
    [InlineData("proj1 2024-04-01 2024-05-01 200.1")]
    [InlineData("proj1 2024-04-01 0830 2024-05-01")]
    public void Match_MultipleDates_InvalidArguments(string arguments)
    {
        var app = GetAppMock(withProfile: true);
        var target = new ActivityAddCommand(app.Object, GetClientMock().Object, this.Console);
        var args = ("act add " + arguments).Split(' ');
        Assert.False(target.ParseArgs(app.Object, args, out var consumed, out var command));
        Assert.Equal(0, consumed);
        Assert.Null(command);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("1001")]
    public async Task MatchAndRun_MultipleDates_NumericCategoryAlias(string alias)
    {
        var app = GetAppMock(withProfile: true);
        var profile = app.Object.CurrentProfile!;
        profile.Data!.ActivityCategories!.Add(new MynatimeProfileDataActivityCategory("23", "Meeting") { Alias = alias });
        var target = new ActivityAddCommand(app.Object, GetClientMock().Object, this.Console);
        var args = new[] { "act", "add", "2024-04-01", "2024-05-01", "7.3", alias };
        Assert.True(target.ParseArgs(app.Object, args, out _, out _));

        await target.Run();

        var pages = profile.Transaction!.Items
            .Select(item => (NewActivityItemPage)MynatimeProfileTransactionManager.Default.GetInstanceOf(item))
            .ToList();
        Assert.Equal(new[] { "23", "23" }, pages.Select(page => page.ActivityId));
        Assert.All(pages, page => Assert.Equal("7.3", page.Duration));
        app.Verify(x => x.PersistProfile(profile), Times.Once);
    }

    [Fact]
    public async Task MatchAndRun_MultipleDates_RejectsUnmatchedSecondNumber()
    {
        var app = GetAppMock(withProfile: true);
        app.SetupProperty(x => x.ExitCode);
        var target = new ActivityAddCommand(app.Object, GetClientMock().Object, this.Console);
        var args = "act add 2024-04-01 2024-05-01 7.3 1".Split(' ');
        Assert.True(target.ParseArgs(app.Object, args, out _, out _));

        await target.Run();

        Assert.NotEqual(0, app.Object.ExitCode);
        Assert.Empty(app.Object.CurrentProfile!.Transaction!.Items);
        app.Verify(x => x.PersistProfile(It.IsAny<MynatimeProfile>()), Times.Never);
    }

    [Fact]
    public void Match_BothDatesBeforeTimes()
    {
        var app = GetAppMock();
        var target = new ActivityAddCommand(app.Object, GetClientMock().Object, this.Console);
        var args = "act add 2024-03-01 2024-03-02 2300 0130 proj1".Split(' ');
        Assert.True(target.ParseArgs(app.Object, args, out _, out _));
        Assert.Equal(new DateTime(2024, 3, 1, 23, 0, 0), target.StartTimeLocal);
        Assert.Equal(new DateTime(2024, 3, 2, 1, 30, 0), target.EndTimeLocal);
        Assert.Null(target.DurationHours);
    }

    [Theory]
    [InlineData("act add 2024-03-01 0830 1730 42")]
    [InlineData("act add 2024-03-01 2.5 42")]
    public void Match_NumericCategoryAfterTimeOrDuration(string arguments)
    {
        var app = GetAppMock();
        var target = new ActivityAddCommand(app.Object, GetClientMock().Object, this.Console);
        Assert.True(target.ParseArgs(app.Object, arguments.Split(' '), out _, out _));
        Assert.Equal("42", target.CategoryArg);
    }

    [Fact]
    public void Match_Category_Date_Duration()
    {
        var args = new string[] { "act", "add", "proj1", "2022-09-18", "2.5", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 0, 0, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);
    }

    [Fact]
    public void Match_Duration_Category()
    {
        var args = new string[] { "act", "add", "2.5", "proj1", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Null(target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);
    }
    
    [Fact]
    public async Task MatchAndRun_Date_TimeStart_TimeEnd_Category_Okay()
    {
        var args = new string[] { "act", "add", "2022-09-18", "925", "1140", "proj1", };
        var app = GetAppMock(withProfile: true);
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Null(target.DurationHours);
        Assert.Equal(new DateTime(2022, 9, 18, 11, 40, 0, DateTimeKind.Local), target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);

        await target.Run();
        var item = Assert.Single(app.Object.CurrentProfile?.Transaction.Items);
        Assert.Equal("{\"ObjectType\":\"Mynatime.Client.NewActivityItemPage\",\"TimeCreatedUtc\":\"2022-09-21T11:36:42Z\",\"FormData\":\"create%5Buser%5D=&create%5Btask%5D=1001&create%5BdateStart%5D=18%2F09%2F2022&create%5BdateEnd%5D=18%2F09%2F2022&create%5BinAt%5D=09%3A25&create%5BoutAt%5D=11%3A40&create%5Bduration%5D=&create%5Bcomment%5D=&submitAdvanced=\"}", item.Element.ToString(Formatting.None));
        app.Verify(x => x.PersistProfile(It.IsAny<MynatimeProfile>()), Times.Once);
        Assert.Null(target.Comment);
    }

    [Fact]
    public void Match_StartDate_TimeStart_EndDate_TimeEnd_Category()
    {
        var args = new string[] { "act", "add", "2022-09-18", "925", "2022-09-19", "1140", "proj1", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Null(target.DurationHours);
        Assert.Equal(new DateTime(2022, 9, 19, 11, 40, 0, DateTimeKind.Local), target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);
    }

    [Fact]
    public void Match_StartDate_TimeStart_EndDate_TimeEnd_Category_CommentShort()
    {
        var args = new string[] { "act", "add", "2022-09-18", "925", "2022-09-19", "1140", "proj1", "-mCodeReview", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Null(target.DurationHours);
        Assert.Equal(new DateTime(2022, 9, 19, 11, 40, 0, DateTimeKind.Local), target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Equal("CodeReview", target.Comment);
    }

    [Fact]
    public void Match_CommentShort_StartDate_TimeStart_EndDate_TimeEnd_Category()
    {
        var args = new string[] { "act", "add", "-mCodeReview", "2022-09-18", "925", "2022-09-19", "1140", "proj1", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Null(target.DurationHours);
        Assert.Equal(new DateTime(2022, 9, 19, 11, 40, 0, DateTimeKind.Local), target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Equal("CodeReview", target.Comment);
    }

    [Fact]
    public void Match_StartDate_TimeStart_TimeEnd_Category()
    {
        var args = new string[] { "act", "add", "2022-09-18", "925", "1140", "proj1", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Null(target.DurationHours);
        Assert.Equal(new DateTime(2022, 9, 18, 11, 40, 0, DateTimeKind.Local), target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);
    }

    [Fact]
    public void Match_TimeStart_TimeEnd_Category()
    {
        var args = new string[] { "act", "add", "925", "1140", "proj1", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 21, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Null(target.DurationHours);
        Assert.Equal(new DateTime(2022, 9, 21, 11, 40, 0, DateTimeKind.Local), target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);
    }

    [Fact]
    public void Match_TimeStart_Duration_Category()
    {
        var args = new string[] { "act", "add", "925", "2.5", "proj1", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 21, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);
    }

    [Fact]
    public void Match_TimeStart_Duration_Category_Extra()
    {
        var args = new string[] { "act", "add", "925", "2.5", "proj1", "qwerty", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.False(result);
        Assert.Equal(new DateTime(2022, 9, 21, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Null(target.Comment);
    }

    [Fact]
    public void Match_Category_Date_Duration_CommentShort2()
    {
        var args = new string[] { "act", "add", "proj1", "2022-09-18", "2.5", "-m", "refresh documentation and publish app", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 0, 0, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Equal("refresh documentation and publish app", target.Comment);
    }

    [Fact]
    public void Match_Category_Date_Duration_CommentShort1()
    {
        var args = new string[] { "act", "add", "proj1", "2022-09-18", "2.5", "-mrefresh documentation and publish app", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 0, 0, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Equal("refresh documentation and publish app", target.Comment);
    }

    [Fact]
    public void Match_Category_Date_Duration_CommentLong()
    {
        var args = new string[] { "act", "add", "proj1", "2022-09-18", "2.5", "--message", "refresh documentation and publish app", };
        var app = GetAppMock();
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 0, 0, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Equal(2.5M, target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);
        Assert.Equal("refresh documentation and publish app", target.Comment);
    }

    [Fact]
    public async Task MatchAndRun_Date_TimeStart_Category_Error()
    {
        var args = new string[] { "act", "add", "2022-09-18", "0925", "proj1", };
        var app = GetAppMock(withProfile: true);
        var tz = app.Object.TimeZoneLocal;
        var client = GetClientMock();
        var target = new ActivityAddCommand(app.Object, client.Object, this.Console);
        var result = target.ParseArgs(app.Object, args, out int consumedArgs, out Command? command);
        Assert.True(result);
        Assert.Equal(new DateTime(2022, 9, 18, 9, 25, 0, DateTimeKind.Local), target.StartTimeLocal);
        Assert.Null(target.DurationHours);
        Assert.Null(target.EndTimeLocal);
        Assert.Equal(tz.Id, target.TimeZoneLocal.Id);
        Assert.Equal("proj1", target.CategoryArg);

        await target.Run();
        Assert.Empty(app.Object.CurrentProfile?.Transaction.Items);
        app.Verify(x => x.PersistProfile(It.IsAny<MynatimeProfile>()), Times.Never);
        Assert.Null(target.Comment);
    }

    [Fact]
    public async Task Run_NoProfile_Error()
    {
        var app = GetAppMock();
        var target = new ActivityAddCommand(app.Object, null!, this.Console);
        await target.Run();
        app.Verify(x => x.PersistProfile(It.IsAny<MynatimeProfile>()), Times.Never);
    }

    private Mock<IManatimeWebClient> GetClientMock()
    {
        var mock = this.mocks.Create<IManatimeWebClient>();
        return mock;
    }

    private Mock<IConsoleApp> GetAppMock(bool withProfile = false, DateTime? localTime = null, TimeZoneInfo? localTz = null, DateTime? utcTime = null)
    {
        var mock = this.mocks.Create<IConsoleApp>();

        MynatimeProfile profile = null;
        mock.SetupGet(x => x.CurrentProfile).Returns(() => profile);
        if (withProfile)
        {
            profile = new MynatimeProfile();
            ActivityTesting.PopulateCategories0(profile.Data.ActivityCategories);
        }

        if (localTime != null && localTz != null)
        {
        }
        else
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                localTz = TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time");
            }
            else
            {
                localTz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki");
            }

            utcTime = new DateTime(2022, 9, 21, 11, 36, 42, DateTimeKind.Utc);
            ////localTime = new DateTime(2022, 9, 21, 13, 36, 42, DateTimeKind.Local);
            ////utcTime = TimeZoneInfo.ConvertTimeToUtc(localTime.Value);
            localTime = TimeZoneInfo.ConvertTimeFromUtc(utcTime.Value, localTz);
        }

        mock.SetupGet(x => x.TimeNowLocal).Returns(localTime.Value);
        mock.SetupGet(x => x.TimeNowUtc).Returns(utcTime.Value);
        mock.SetupGet(x => x.TimeZoneLocal).Returns(localTz);

        mock.Setup(x => x.PersistProfile(It.IsAny<MynatimeProfile>())).Returns(Task.CompletedTask).Verifiable();

        return mock;
    }
}
