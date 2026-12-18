// src/Gordian.App/Services/ServerCertificatePrompt.cs
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network.LandSandBoat;

namespace Gordian.App.Services
{
    /// <summary>
    /// Asks about untrusted LandSandBoat certificates (#445) one at a time (#1385). Logins run at the same time, so
    /// several can meet the same new certificate together; the prompt shows one question at a time, and a newer
    /// question used to refuse the one on screen. A login waits for the question before it, and a certificate that
    /// question just settled gets the same answer without asking again. Answers are kept only while logins are
    /// waiting, so a refusal does not stick: the next launch asks again.
    /// </summary>
    public sealed class ServerCertificatePrompt
    {
        private readonly Func<ServerCertificateInfo, CancellationToken, Task<bool>> _ask;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<string, bool> _answers = new(StringComparer.OrdinalIgnoreCase);
        private int _waiting;

        /// <param name="ask">Shows one question and completes with the user's answer (false when cancelled).</param>
        public ServerCertificatePrompt(Func<ServerCertificateInfo, CancellationToken, Task<bool>> ask)
        {
            _ask = ask ?? throw new ArgumentNullException(nameof(ask));
        }

        /// <summary>Whether the user trusts <paramref name="info"/>; false when <paramref name="ct"/> is cancelled first.</summary>
        public async Task<bool> ConfirmAsync(ServerCertificateInfo info, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(info);
            string key = $"{info.Host}:{info.Port}|{info.Sha256Fingerprint}";
            Interlocked.Increment(ref _waiting);
            try
            {
                try
                {
                    await _gate.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                try
                {
                    lock (_answers)
                    {
                        if (_answers.TryGetValue(key, out bool settled)) return settled;
                    }
                    bool answer = await _ask(info, ct).ConfigureAwait(false);
                    // A question this login gave up on (it timed out) answers nobody else.
                    if (!ct.IsCancellationRequested)
                    {
                        lock (_answers) _answers[key] = answer;
                    }
                    return answer;
                }
                finally
                {
                    _gate.Release();
                }
            }
            finally
            {
                if (Interlocked.Decrement(ref _waiting) == 0)
                {
                    lock (_answers) _answers.Clear();
                }
            }
        }
    }
}
