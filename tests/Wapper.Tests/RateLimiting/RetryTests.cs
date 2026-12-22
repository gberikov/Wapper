using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Wapper.Internal;
using Wapper.RateLimiting;
using Wapper.Tests.Fakes;

namespace Wapper.Tests.RateLimiting;

/// <summary>
/// The retry loop end to end: a rejection from the Cloud API, a backoff on the fake clock,
/// and another attempt.
/// </summary>
public class RetryTests
{
    private const string Ok = """{"error":{"code":0}}""";

    private static readonly WhatsAppCredentials Credentials = new()
    {
        AccessToken = "token-abc",
        PhoneNumberId = "106540352242922",
        WhatsAppBusinessAccountId = "waba-1",
    };

    private static string Rejection(int code) =>
        $$$"""{"error":{"message":"rejected","type":"OAuthException","code":{{{code}}}}}""";

    [Fact]
    public async Task A_throughput_rejection_is_retried_and_then_succeeds()
    {
        var handler = StubHttpMessageHandler.Sequence(
            (HttpStatusCode.BadRequest, Rejection(WhatsAppErrorCodes.MessageThroughputReached)),
            (HttpStatusCode.OK, Ok));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);
        var started = time.GetUtcNow();

        await Clock.RunAsync(time, SendAsync(client));

        Assert.Equal(2, handler.Requests.Count);
        // The first backoff Meta documents is 4^0 seconds.
        Assert.True(time.GetUtcNow() - started >= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Retries_run_out_and_the_caller_is_told_which_budget_it_was()
    {
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.BadRequest,
            Rejection(WhatsAppErrorCodes.PairRateLimitReached));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time, options => options.RateLimits.MaxRetries = 2);

        var exception = await Assert.ThrowsAsync<WhatsAppRateLimitedException>(
            () => Clock.RunAsync(time, SendAsync(client)));

        // The first attempt plus two retries.
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(RateLimitBudget.RecipientPair, exception.Scope.Budget);
        Assert.Equal(WhatsAppErrorCodes.PairRateLimitReached, exception.Error!.Code);
        Assert.True(exception.RetryAfter > TimeSpan.Zero);
    }

    [Theory]
    [InlineData(GraphCallKind.Other, WhatsAppErrorCodes.BusinessAccountRateLimitReached)]
    [InlineData(GraphCallKind.Management, WhatsAppErrorCodes.MessageThroughputReached)]
    [InlineData(GraphCallKind.Message, WhatsAppErrorCodes.PairRateLimitReached)]
    internal async Task A_rejection_against_a_budget_the_call_does_not_pace_still_waits_out_the_backoff(
        GraphCallKind kind,
        int code)
    {
        // The hold lands on a scope this call never waits on — an account limit on a raw
        // call, or a pair limit on a message with no known recipient — so the limiter alone
        // would let the retry straight through.
        var handler = StubHttpMessageHandler.Sequence(
            (HttpStatusCode.BadRequest, Rejection(code)),
            (HttpStatusCode.OK, Ok));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);
        var started = time.GetUtcNow();

        await Clock.RunAsync(time, client.SendAsync(
            NewRequest() with { Kind = kind },
            WhatsAppJsonContext.Default.GraphErrorEnvelope,
            TestContext.Current.CancellationToken));

        Assert.Equal(2, handler.Requests.Count);
        Assert.True(time.GetUtcNow() - started >= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Every_configured_retry_is_actually_spent()
    {
        // The defaults are four retries spread over Meta's documented 1, 4, 16 and 64
        // seconds. The last of those is longer than the default 30-second MaxWait, and MaxWait
        // is what the limiter refuses on — so a client that applied it to its own backoff
        // would quietly stop after three, and report the wait rather than the rejection.
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.BadRequest,
            Rejection(WhatsAppErrorCodes.MessageThroughputReached));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);

        var exception = await Assert.ThrowsAsync<WhatsAppRateLimitedException>(
            () => Clock.RunAsync(time, SendAsync(client)));

        // The first attempt plus the four retries the options ask for.
        Assert.Equal(5, handler.Requests.Count);

        // And the caller is told what the Cloud API actually said, not what this client
        // decided about its own patience.
        Assert.Equal(WhatsAppErrorCodes.MessageThroughputReached, exception.Error!.Code);
        Assert.IsType<WhatsAppApiException>(exception.InnerException);
    }

    [Theory]
    [InlineData(GraphCallKind.Management, true)]
    [InlineData(GraphCallKind.Management, false)]
    // Does not pace against the account budget, so only the estimate can stop its retries.
    [InlineData(GraphCallKind.Other, true)]
    internal async Task An_account_block_longer_than_MaxWait_is_reported_at_once_with_Meta_s_estimate(
        GraphCallKind kind,
        bool retryable)
    {
        var handler = StubHttpMessageHandler.ReturningWithHeader(
            HttpStatusCode.BadRequest,
            Rejection(WhatsAppErrorCodes.BusinessAccountRateLimitReached),
            GraphUsageHeaders.BusinessUseCaseUsageHeader,
            AccountUsage(minutes: 15));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);
        var started = time.GetUtcNow();

        var exception = await Assert.ThrowsAsync<WhatsAppRateLimitedException>(() => Clock.RunAsync(time, client.SendAsync(
            NewRequest() with { Kind = kind, Retryable = retryable },
            WhatsAppJsonContext.Default.GraphErrorEnvelope,
            TestContext.Current.CancellationToken)));

        Assert.Single(handler.Requests);
        Assert.Equal(started, time.GetUtcNow());
        Assert.Equal(TimeSpan.FromMinutes(15), exception.RetryAfter);
        Assert.Equal(WhatsAppErrorCodes.BusinessAccountRateLimitReached, exception.Error!.Code);
        Assert.IsType<WhatsAppApiException>(exception.InnerException);
    }

    [Fact]
    public async Task An_account_block_within_MaxWait_is_waited_out_and_retried()
    {
        var attempts = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            var rejected = attempts++ == 0;
            var response = new HttpResponseMessage(rejected ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            {
                Content = new StringContent(
                    rejected ? Rejection(WhatsAppErrorCodes.BusinessAccountRateLimitReached) : Ok,
                    Encoding.UTF8,
                    "application/json"),
            };

            if (rejected)
            {
                response.Headers.TryAddWithoutValidation(
                    GraphUsageHeaders.BusinessUseCaseUsageHeader,
                    AccountUsage(minutes: 1));
            }

            return response;
        });
        var time = new FakeTimeProvider();
        var client = CreateClient(
            handler,
            time,
            options => options.RateLimits.MaxWait = TimeSpan.FromMinutes(2));
        var started = time.GetUtcNow();

        await Clock.RunAsync(time, client.SendAsync(
            NewRequest() with { Kind = GraphCallKind.Management },
            WhatsAppJsonContext.Default.GraphErrorEnvelope,
            TestContext.Current.CancellationToken));

        Assert.Equal(2, handler.Requests.Count);
        Assert.True(time.GetUtcNow() - started >= TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_retry_the_limiter_refuses_still_carries_what_the_api_said()
    {
        // The rejection is about throughput, and its usage header holds the application back
        // for a minute: longer than the retry will wait.
        var handler = StubHttpMessageHandler.ReturningWithHeader(
            HttpStatusCode.BadRequest,
            Rejection(WhatsAppErrorCodes.MessageThroughputReached),
            GraphUsageHeaders.AppUsageHeader,
            """{"call_count":100,"total_time":25,"total_cputime":25}""");
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);

        var exception = await Assert.ThrowsAsync<WhatsAppRateLimitedException>(
            () => Clock.RunAsync(time, SendAsync(client)));

        Assert.Equal(RateLimitBudget.ApplicationRequests, exception.Scope.Budget);
        Assert.Equal(TimeSpan.FromMinutes(1), exception.RetryAfter);
        Assert.Equal(WhatsAppErrorCodes.MessageThroughputReached, exception.Error!.Code);
    }

    [Fact]
    public async Task A_hold_is_recorded_on_the_caller_s_token_rather_than_the_timeout_s()
    {
        var limiter = new TokenCapturingLimiter();
        var client = new GraphApiClient(
            new HttpClient(StubHttpMessageHandler.ReturningWithHeader(
                HttpStatusCode.OK,
                Ok,
                GraphUsageHeaders.AppUsageHeader,
                """{"call_count":100,"total_time":25,"total_cputime":25}""")),
            new StubCredentialsProvider(Credentials),
            limiter,
            new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
            new FakeTimeProvider());

        await SendAsync(client);

        Assert.Equal(TestContext.Current.CancellationToken, limiter.PenaliseToken);
    }

    private static string AccountUsage(int minutes) => $$"""
        {"waba-1":[{"type":"whatsapp","call_count":100,"total_time":1,"total_cputime":1,
                    "estimated_time_to_regain_access":{{minutes}}}]}
        """.ReplaceLineEndings(string.Empty);

    private sealed class TokenCapturingLimiter : IWhatsAppRateLimiter
    {
        public CancellationToken? PenaliseToken { get; private set; }

        public ValueTask WaitAsync(
            IReadOnlyList<RateLimitRequest> requests,
            TimeSpan maxWait,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask PenaliseAsync(
            RateLimitScope scope,
            TimeSpan duration,
            CancellationToken cancellationToken = default)
        {
            PenaliseToken = cancellationToken;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task A_timeout_is_reported_as_a_timeout_rather_than_as_a_cancellation()
    {
        // The per-tenant timeout is enforced with a token, so it surfaces as a cancellation
        // that looks exactly like the caller's own. A request handler would log a client
        // disconnect for what is really an unreachable Cloud API.
        var time = new FakeTimeProvider();
        var client = new GraphApiClient(
            new HttpClient(new HangingHttpMessageHandler()) { Timeout = Timeout.InfiniteTimeSpan },
            new StubCredentialsProvider(Credentials),
            new InMemoryRateLimiter(time),
            new StaticOptionsMonitor<WhatsAppOptions>(
                new WhatsAppOptions { Timeout = TimeSpan.FromSeconds(30) }),
            time);

        var exception = await Assert.ThrowsAsync<WhatsAppException>(() => Clock.RunAsync(time, SendAsync(client)));

        Assert.IsNotType<TaskCanceledException>(exception);
        Assert.Contains("timeout", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_caller_s_own_cancellation_is_still_a_cancellation()
    {
        var time = new FakeTimeProvider();
        var client = new GraphApiClient(
            new HttpClient(new HangingHttpMessageHandler()) { Timeout = Timeout.InfiniteTimeSpan },
            new StubCredentialsProvider(Credentials),
            new InMemoryRateLimiter(time),
            new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
            time);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(
            NewRequest() with { Kind = GraphCallKind.Message, Recipient = "79000000001" },
            WhatsAppJsonContext.Default.GraphErrorEnvelope,
            cancellation.Token));
    }

    [Fact]
    public async Task A_rejection_retrying_cannot_clear_is_not_retried()
    {
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.BadRequest,
            Rejection(WhatsAppErrorCodes.UserOptedOut));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);

        var exception = await Assert.ThrowsAsync<WhatsAppApiException>(
            () => Clock.RunAsync(time, SendAsync(client)));

        Assert.Single(handler.Requests);
        Assert.Equal(WhatsAppErrorCodes.UserOptedOut, exception.Code);
        Assert.IsNotType<WhatsAppRateLimitedException>(exception);
    }

    [Fact]
    public async Task Every_attempt_gets_a_freshly_built_body()
    {
        var handler = StubHttpMessageHandler.Sequence(
            (HttpStatusCode.BadRequest, Rejection(WhatsAppErrorCodes.MessageThroughputReached)),
            (HttpStatusCode.OK, Ok));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);

        await Clock.RunAsync(time, client.SendAsync(
            NewRequest() with
            {
                Method = HttpMethod.Post,
                Content = () => JsonContent.Create(
                    new GraphErrorEnvelope { Error = new GraphError { Code = 7 } },
                    WhatsAppJsonContext.Default.GraphErrorEnvelope),
            },
            WhatsAppJsonContext.Default.GraphErrorEnvelope,
            TestContext.Current.CancellationToken));

        // The body of the first attempt has already gone to the wire and cannot be rewound,
        // so a retry that reused it would send nothing at all.
        Assert.Equal(2, handler.Bodies.Count);
        Assert.All(handler.Bodies, body =>
            Assert.Contains("\"code\":7", body, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_usage_header_over_the_threshold_holds_the_next_call_back()
    {
        var handler = StubHttpMessageHandler.ReturningWithHeader(
            HttpStatusCode.OK,
            Ok,
            GraphUsageHeaders.AppUsageHeader,
            """{"call_count":100,"total_time":25,"total_cputime":25}""");
        var time = new FakeTimeProvider();
        // Long enough to sit out the hold rather than be refused on the spot.
        var client = CreateClient(
            handler,
            time,
            options => options.RateLimits.MaxWait = TimeSpan.FromMinutes(5));

        await SendAsync(client);

        var started = time.GetUtcNow();
        await Clock.RunAsync(time, SendAsync(client));

        // Meta throttles at 100 percent. Seeing it on a successful response is the only
        // chance to slow down before the wall rather than after it.
        Assert.True(time.GetUtcNow() - started >= TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task A_hold_longer_than_the_caller_will_wait_fails_fast_instead_of_parking_it()
    {
        var handler = StubHttpMessageHandler.ReturningWithHeader(
            HttpStatusCode.OK,
            Ok,
            GraphUsageHeaders.AppUsageHeader,
            """{"call_count":100,"total_time":25,"total_cputime":25}""");
        var time = new FakeTimeProvider();
        var client = CreateClient(
            handler,
            time,
            options => options.RateLimits.MaxWait = TimeSpan.FromSeconds(30));

        await SendAsync(client);

        // The hold is a minute and the caller will wait thirty seconds. Parking a request
        // handler past its own patience is worse than telling it now.
        var exception = await Assert.ThrowsAsync<WhatsAppRateLimitedException>(
            () => Clock.RunAsync(time, SendAsync(client)));

        Assert.Equal(RateLimitBudget.ApplicationRequests, exception.Scope.Budget);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_usage_header_below_the_threshold_changes_nothing()
    {
        var handler = StubHttpMessageHandler.ReturningWithHeader(
            HttpStatusCode.OK,
            Ok,
            GraphUsageHeaders.AppUsageHeader,
            """{"call_count":28,"total_time":25,"total_cputime":25}""");
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);

        await SendAsync(client);

        var started = time.GetUtcNow();
        await SendAsync(client);

        Assert.Equal(started, time.GetUtcNow());
    }

    [Fact]
    public async Task Turning_the_limiter_off_leaves_every_rejection_to_the_caller()
    {
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.BadRequest,
            Rejection(WhatsAppErrorCodes.MessageThroughputReached));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time, options => options.RateLimits.Enabled = false);

        await Assert.ThrowsAsync<WhatsAppApiException>(() => SendAsync(client));

        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(GraphCallKind.Message, RateLimitBudget.PhoneNumberThroughput, true)]
    [InlineData(GraphCallKind.Message, RateLimitBudget.RecipientPair, true)]
    [InlineData(GraphCallKind.Message, RateLimitBudget.BusinessAccountRequests, false)]
    [InlineData(GraphCallKind.Management, RateLimitBudget.BusinessAccountRequests, true)]
    [InlineData(GraphCallKind.Management, RateLimitBudget.PhoneNumberThroughput, false)]
    [InlineData(GraphCallKind.Other, RateLimitBudget.PhoneNumberThroughput, false)]
    internal void A_call_spends_only_the_budgets_that_apply_to_it(
        GraphCallKind kind,
        RateLimitBudget budget,
        bool expected)
    {
        var budgets = GraphApiClient.BuildBudgets(
            NewRequest() with { Kind = kind, Recipient = "79000000001" },
            new WhatsAppRateLimitOptions());

        Assert.Equal(expected, budgets.Any(b => b.Scope.Budget == budget));
    }

    [Fact]
    public void Every_call_carries_the_application_budget()
    {
        // It is never paced, but it is the only way a platform-level block can stop the
        // tenant instead of only the call that discovered it.
        foreach (var kind in Enum.GetValues<GraphCallKind>())
        {
            var budgets = GraphApiClient.BuildBudgets(
                NewRequest() with { Kind = kind },
                new WhatsAppRateLimitOptions());

            Assert.Contains(budgets, b => b.Scope.Budget == RateLimitBudget.ApplicationRequests);
        }
    }

    [Fact]
    public void A_message_without_a_known_recipient_skips_the_pair_budget()
    {
        var budgets = GraphApiClient.BuildBudgets(
            NewRequest() with { Kind = GraphCallKind.Message, Recipient = null },
            new WhatsAppRateLimitOptions());

        Assert.DoesNotContain(budgets, b => b.Scope.Budget == RateLimitBudget.RecipientPair);
    }

    [Fact]
    public void The_business_account_budget_falls_back_to_the_phone_number()
    {
        // A tenant that only ever sends messages has no reason to configure the account id,
        // but a management call still has to be counted against something stable.
        var budgets = GraphApiClient.BuildBudgets(
            NewRequest() with
            {
                Kind = GraphCallKind.Management,
                Credentials = Credentials with { WhatsAppBusinessAccountId = null },
            },
            new WhatsAppRateLimitOptions());

        Assert.Contains(
            budgets,
            b => b.Scope.Budget == RateLimitBudget.BusinessAccountRequests
                 && b.Scope.Key == Credentials.PhoneNumberId);
    }

    private static GraphRequest NewRequest() => new()
    {
        Tenant = WhatsAppTenant.Default,
        Credentials = Credentials,
        Method = HttpMethod.Get,
        Path = "whatever",
    };

    private static Task SendAsync(GraphApiClient client) => client.SendAsync(
        NewRequest() with { Kind = GraphCallKind.Message, Recipient = "79000000001" },
        WhatsAppJsonContext.Default.GraphErrorEnvelope,
        TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_retry_and_the_hold_it_imposes_are_logged_without_the_customer_s_number()
    {
        var handler = StubHttpMessageHandler.Sequence(
            (HttpStatusCode.BadRequest, Rejection(WhatsAppErrorCodes.PairRateLimitReached)),
            (HttpStatusCode.OK, Ok));
        var time = new FakeTimeProvider();
        var logger = new RecordingLogger<GraphApiClient>();
        var client = CreateClient(handler, time, logger: logger);

        await Clock.RunAsync(time, SendAsync(client));

        // A caller watching a send take sixty seconds deserves to be told why, and the log
        // is the only place it can be told.
        var retry = Assert.Single(logger.Lines, line => line.Event.Id == 1);
        Assert.Equal(LogLevel.Information, retry.Level);
        Assert.Contains("131056", retry.Message, StringComparison.Ordinal);

        var hold = Assert.Single(logger.Lines, line => line.Event.Id == 2);
        Assert.Equal(LogLevel.Warning, hold.Level);
        Assert.Contains("RecipientPair", hold.Message, StringComparison.Ordinal);
        // The pair scope is keyed by the customer's number, which is not something to log.
        Assert.DoesNotContain("79000000001", hold.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_span_covers_the_whole_call_including_the_retries_it_took()
    {
        var handler = StubHttpMessageHandler.Sequence(
            (HttpStatusCode.BadRequest, Rejection(WhatsAppErrorCodes.MessageThroughputReached)),
            (HttpStatusCode.OK, Ok));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);

        using var recorder = new ActivityRecorder();

        await Clock.RunAsync(time, SendAsync(client));

        // One span for the logical call, not one per attempt: that is what the caller
        // experienced, and the attempts show up separately if the host instruments
        // HttpClient as well.
        var activity = Assert.Single(recorder.Activities);
        Assert.Equal(ActivityStatusCode.Ok, activity.Status);
        Assert.Equal(1, activity.GetTagItem("wapper.attempts"));
        Assert.Equal(WhatsAppErrorCodes.MessageThroughputReached, activity.GetTagItem("wapper.last_error_code"));
    }

    [Fact]
    public async Task A_failed_call_says_on_the_span_what_the_api_objected_to()
    {
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.BadRequest,
            Rejection(WhatsAppErrorCodes.UserOptedOut));
        var time = new FakeTimeProvider();
        var client = CreateClient(handler, time);

        using var recorder = new ActivityRecorder();

        await Assert.ThrowsAsync<WhatsAppApiException>(() => Clock.RunAsync(time, SendAsync(client)));

        var activity = Assert.Single(recorder.Activities);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(WhatsAppErrorCodes.UserOptedOut, activity.GetTagItem("wapper.error_code"));
        Assert.Equal(400, activity.GetTagItem("http.response.status_code"));

        // The message can carry Meta's error_data.details, which may echo customer data.
        Assert.Null(activity.StatusDescription);

        // The recipient is a customer's phone number, and a trace backend is not a place to
        // put one. The business's own number says which of your numbers was slow.
        Assert.Equal("106540352242922", activity.GetTagItem("wapper.phone_number_id"));
        Assert.DoesNotContain(activity.Tags, tag => tag.Value == "79000000001");
    }

    private static GraphApiClient CreateClient(
        StubHttpMessageHandler handler,
        FakeTimeProvider time,
        Action<WhatsAppOptions>? configure = null,
        RecordingLogger<GraphApiClient>? logger = null)
    {
        var options = new WhatsAppOptions();
        configure?.Invoke(options);

        return new GraphApiClient(
            new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
            new StubCredentialsProvider(Credentials),
            new InMemoryRateLimiter(time),
            new StaticOptionsMonitor<WhatsAppOptions>(options),
            time,
            logger);
    }
}
