// tests/Gordian.App.Tests/Services/ServerCertificatePromptTests.cs
using System;
using System.Net.Security;
using System.Threading;
using System.Threading.Tasks;
using Gordian.App.Services;
using Gordian.Core.Network.LandSandBoat;
using Xunit;

namespace Gordian.App.Tests.Services
{
    /// <summary>Certificate questions from logins that run together are asked one at a time, and once (#1385).</summary>
    public class ServerCertificatePromptTests
    {
        private static ServerCertificateInfo Certificate(string fingerprint = "AA:BB", int port = 54231) =>
            new("lsb.example", port, fingerprint, "CN=lsb", "CN=lsb", DateTime.UnixEpoch, DateTime.UnixEpoch.AddYears(10),
                SslPolicyErrors.RemoteCertificateChainErrors, null);

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task TwoLoginsMeetingTheSameCertificate_AreAskedOnce()
        {
            int asked = 0;
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prompt = new ServerCertificatePrompt((_, _) =>
            {
                Interlocked.Increment(ref asked);
                return answer.Task;
            });

            var first = prompt.ConfirmAsync(Certificate(), Ct);
            var second = prompt.ConfirmAsync(Certificate(), Ct);
            Assert.False(second.IsCompleted); // waits for the question on screen instead of replacing it
            answer.SetResult(true);

            Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            Assert.True(await second.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            Assert.Equal(1, asked);
        }

        [Fact]
        public async Task ARefusal_AnswersTheWaitingLogins_ButTheNextLaunchIsAskedAgain()
        {
            int asked = 0;
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prompt = new ServerCertificatePrompt((_, _) => Interlocked.Increment(ref asked) == 1 ? answer.Task : Task.FromResult(true));

            var first = prompt.ConfirmAsync(Certificate(), Ct);
            var second = prompt.ConfirmAsync(Certificate(), Ct);
            answer.SetResult(false);
            Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(10), Ct));

            Assert.True(await prompt.ConfirmAsync(Certificate(), Ct));
            Assert.Equal(2, asked);
        }

        [Fact]
        public async Task ADifferentCertificate_IsAskedAboutItself()
        {
            int asked = 0;
            var prompt = new ServerCertificatePrompt((_, _) =>
            {
                Interlocked.Increment(ref asked);
                return Task.FromResult(true);
            });
            Assert.True(await prompt.ConfirmAsync(Certificate("AA:BB"), Ct));
            Assert.True(await prompt.ConfirmAsync(Certificate("CC:DD"), Ct));
            Assert.True(await prompt.ConfirmAsync(Certificate("AA:BB", port: 54232), Ct));
            Assert.Equal(3, asked);
        }

        [Fact]
        public async Task ALoginThatGivesUpWhileWaiting_IsRefused_AndTheQuestionOnScreenStays()
        {
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prompt = new ServerCertificatePrompt((_, _) => answer.Task);
            using var giveUp = new CancellationTokenSource();

            var first = prompt.ConfirmAsync(Certificate(), Ct);
            var second = prompt.ConfirmAsync(Certificate(), giveUp.Token);
            giveUp.Cancel();

            Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            Assert.False(first.IsCompleted);
            answer.SetResult(true);
            Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        }
    }
}
