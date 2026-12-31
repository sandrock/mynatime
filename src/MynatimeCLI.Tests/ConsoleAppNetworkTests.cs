namespace Mynatime.CLI.Tests;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mynatime.Client;
using Mynatime.Infrastructure;
using Spectre.Console;
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

public class ConsoleAppNetworkTests
{
    [Theory]
    [InlineData(false, "Network request failed", "Host [unreachable]")]
    [InlineData(true, "Network request timed out", "Request timed out")]
    public async Task Commit_Offline_ReportsErrorAndKeepsPendingProfile(bool timeout, string expectedError, string detail)
    {
        var error = timeout
            ? (Exception)new TaskCanceledException(detail, new TimeoutException())
            : new HttpRequestException(detail);
        using var fixture = new CommitFixture(error);
        await fixture.SavePendingProfile();
        var before = File.ReadAllBytes(fixture.ProfilePath);

        await fixture.App.Run(new[] { "--config-directory", fixture.DirectoryPath, "commit" });

        Assert.NotEqual(0, fixture.App.ExitCode);
        Assert.Contains(expectedError, fixture.Output.ToString());
        Assert.Contains(detail, fixture.Output.ToString());
        Assert.DoesNotContain("Unhandled exception", fixture.Output.ToString());
        Assert.Equal(1, fixture.Handler.RequestCount);
        Assert.Equal(before, File.ReadAllBytes(fixture.ProfilePath));
    }

    [Fact]
    public async Task Commit_UnexpectedError_StillPropagates()
    {
        using var fixture = new CommitFixture(new InvalidOperationException("unexpected programming error"));
        await fixture.SavePendingProfile();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.App.Run(
            new[] { "--config-directory", fixture.DirectoryPath, "commit" }));
    }

    [Fact]
    public async Task Commit_CancelledWithoutTimeout_StillPropagates()
    {
        using var fixture = new CommitFixture(new OperationCanceledException("cancelled"));
        await fixture.SavePendingProfile();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.App.Run(
            new[] { "--config-directory", fixture.DirectoryPath, "commit" }));
    }

    [Fact]
    public async Task Commit_NoPendingOperations_DoesNotConnect()
    {
        using var fixture = new CommitFixture(new HttpRequestException("unreachable"));
        await new MynatimeProfile { NextVersionCheckUtc = DateTime.UtcNow.AddHours(1) }
            .SaveToFile(fixture.ProfilePath);

        await fixture.App.Run(new[] { "--config-directory", fixture.DirectoryPath, "commit" });

        Assert.Equal(0, fixture.App.ExitCode);
        Assert.Equal(0, fixture.Handler.RequestCount);
        Assert.Contains("No pending operation", fixture.Output.ToString());
    }

    private sealed class CommitFixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "mynatime-test-" + Guid.NewGuid());
        public string ProfilePath => Path.Combine(DirectoryPath, "profile.json");
        public StringWriter Output { get; } = new StringWriter();
        public FailingHandler Handler { get; }
        private readonly ManatimeWebClient client;
        public ConsoleApp App { get; }

        public CommitFixture(Exception failure)
        {
            Directory.CreateDirectory(DirectoryPath);
            var console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Out = new AnsiConsoleOutput(Output),
            });
            Handler = new FailingHandler(failure);
            client = new ManatimeWebClient();
            client.Http.Dispose();
            client.Http = new HttpClient(Handler);
            App = new ConsoleApp(NullLogger<ConsoleApp>.Instance,
                Options.Create(new AppSettings { Title = "Mynatime test" }), client, console);
        }

        public async Task SavePendingProfile()
        {
            var profile = new MynatimeProfile { NextVersionCheckUtc = DateTime.UtcNow.AddHours(1) };
            var pending = new NewActivityItemPage { ActivityId = "test", Comment = "pending work" };
            profile.Transaction!.Add(pending.ToTransactionItem(null, DateTime.UtcNow));
            await profile.SaveToFile(ProfilePath);
        }

        public void Dispose()
        {
            client.Http.Dispose();
            client.HttpHandler.Dispose();
            Output.Dispose();
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        private readonly Exception failure;
        public int RequestCount { get; private set; }

        public FailingHandler(Exception failure)
        {
            this.failure = failure;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromException<HttpResponseMessage>(failure);
        }
    }
}
