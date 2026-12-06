// tests/Gordian.Core.Tests/Shared/TestMasterKeyIsolation.cs
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Gordian.Core.Profiles;

namespace Gordian.Tests.Shared
{
    /// <summary>
    /// Gives every test run its own random profile master key before any test runs (#531), so a test that encrypts or
    /// loads a profile never reads, creates or migrates the developer's real key (the OS key store or
    /// <c>~/.gordian_key</c>).
    /// </summary>
    internal static class TestMasterKeyIsolation
    {
        [ModuleInitializer]
        internal static void Isolate() => MasterKeyStore.UseKeyForTests(RandomNumberGenerator.GetBytes(32));
    }
}
