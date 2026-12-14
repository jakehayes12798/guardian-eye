using System.Collections.Concurrent;
using System.Reflection;
using GuardianEye.Lens.Bills.Interfaces;
using GuardianEye.Lens.Bills.Models;
using GuardianEye.Lens.Bills.Services;
using GuardianEye.Lens.Bills.Sources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using Npgsql;

namespace GuardianEye.Tests;

public class BillsOrchestratorTests
{
    private static IConfiguration Config => new ConfigurationBuilder().Build();

    [Fact]
    public async Task MissingCredentialsAreIsolatedAndHistoryOutagePreservesLiveResults()
    {
        await using var db = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Timeout=1"
        );
        var logger = new CaptureLog();
        var sources = new IBillSource[]
        {
            new FirstEnergyBillSource(NullLogger<FirstEnergyBillSource>.Instance, Config),
            new SuccessfulSource(),
            new SensitiveFailureSource(),
        };
        var results = await new BillsOrchestrator(sources, logger, Config, new(db)).RunAllAsync(
            () =>
                Task.FromResult(FakePlaywright())
        );
        Assert.False(results[0].Success);
        Assert.Contains("FirstEnergy:Username", results[0].Message);
        Assert.Contains("PostgreSQL bill history is unavailable", results[0].Message);
        Assert.True(results[1].Success);
        Assert.Equal(12.50m, results[1].AmountDue);
        Assert.Contains("PostgreSQL bill history is unavailable", results[1].Message);
        Assert.False(results[2].Success);
        Assert.Contains("failed during login", results[2].Message);
        Assert.DoesNotContain("synthetic-sensitive", results[2].Message);
        Assert.Contains(logger.Messages, line => line.Contains("FirstEnergy:Username"));
        Assert.DoesNotContain(logger.Messages, line => line.Contains("synthetic-sensitive"));
    }

    [DbFact]
    public async Task BrowserStartupFailureUsesStoredBillWithoutEchoingBrowserError()
    {
        await using var db = NpgsqlDataSource.Create(
            Environment.GetEnvironmentVariable(DbFactAttribute.Variable)!
        );
        var history = new BillHistory(db);
        await history.MigrateAsync();
        var logger = new CaptureLog();
        var orchestration = new BillsOrchestrator(
            [new BrowserOutageSource()],
            logger,
            Config,
            history
        );
        var now = DateTime.UtcNow;
        await history.ApplyAsync(
            nameof(BrowserOutageSource),
            new BillReport
            {
                Success = true,
                AmountDue = 32m,
                FetchedAt = now,
                Name = "Synthetic bill",
            }
        );
        var result = Assert.Single(
            await orchestration.RunAllAsync(() =>
                Task.FromException<IPlaywright>(new PlaywrightException("synthetic-sensitive"))
            )
        );
        Assert.True(result.IsCached);
        Assert.False(result.Success);
        Assert.Equal(32m, result.AmountDue);
        Assert.Equal(now, result.FetchedAt, TimeSpan.FromMilliseconds(1));
        Assert.Contains("browser could not start", result.Message);
        Assert.DoesNotContain("synthetic-sensitive", result.Message);
        Assert.DoesNotContain(logger.Messages, line => line.Contains("synthetic-sensitive"));
    }

    private static IPlaywright FakePlaywright()
    {
        var page = TestProxy<IPage>.Create(_ =>
            throw new InvalidOperationException("Unexpected browser access.")
        );
        var context = TestProxy<IBrowserContext>.Create(method =>
            method switch
            {
                nameof(IBrowserContext.NewPageAsync) => Task.FromResult(page),
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ => throw new NotSupportedException(method),
            }
        );
        var browser = TestProxy<IBrowser>.Create(method =>
            method switch
            {
                nameof(IBrowser.NewContextAsync) => Task.FromResult(context),
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ => throw new NotSupportedException(method),
            }
        );
        var type = TestProxy<IBrowserType>.Create(method =>
            method == nameof(IBrowserType.LaunchAsync)
                ? Task.FromResult(browser)
                : throw new NotSupportedException(method)
        );
        return TestProxy<IPlaywright>.Create(method =>
            method switch
            {
                "get_Chromium" => type,
                nameof(IDisposable.Dispose) => null,
                _ => throw new NotSupportedException(method),
            }
        );
    }

    public class TestProxy<T> : DispatchProxy
        where T : class
    {
        private Func<string, object?> _handle = null!;

        public static T Create(Func<string, object?> handle)
        {
            var proxy = DispatchProxy.Create<T, TestProxy<T>>();
            ((TestProxy<T>)(object)proxy)._handle = handle;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            _handle(targetMethod!.Name);
    }

    private class SuccessfulSource : IBillSource
    {
        public virtual Task LoginAsync(IPage page) => Task.CompletedTask;

        public Task<BillReport> FetchBillDataAsync(IPage page) =>
            Task.FromResult(
                new BillReport
                {
                    Name = "Synthetic bill",
                    Success = true,
                    AmountDue = 12.50m,
                }
            );
    }

    private sealed class BrowserOutageSource : SuccessfulSource { }

    private sealed class SensitiveFailureSource : SuccessfulSource
    {
        public override Task LoginAsync(IPage page) =>
            throw new InvalidOperationException("synthetic-sensitive");
    }

    private sealed class CaptureLog : ILogger<BillsOrchestrator>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel level,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Enqueue(formatter(state, exception));
    }
}
