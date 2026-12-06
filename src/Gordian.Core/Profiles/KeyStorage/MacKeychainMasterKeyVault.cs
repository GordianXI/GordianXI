// src/Gordian.Core/Profiles/KeyStorage/MacKeychainMasterKeyVault.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gordian.Core.Profiles.KeyStorage
{
    /// <summary>
    /// macOS: the master key as a generic password item in the user's login Keychain (#531), service
    /// <c>GordianXI_MasterAppKey</c>, account <c>MasterKey</c>, through Security.framework's <c>SecItem*</c> functions
    /// called directly (no package). The item holds the key as 64 hex digits. macOS may ask once to let GordianXI read
    /// it, and again after an update changes the app's signature. Deny (<c>errSecUserCanceled</c>, -128), a failed
    /// keychain password (<c>errSecAuthFailed</c>) and no way to ask (<c>errSecInteractionNotAllowed</c>, -25308, e.g.
    /// started over SSH) read as <see cref="VaultReadStatus.Refused"/>: the item is left exactly as it is and no new key
    /// is made (PR #830). Only an item that is not a key is <see cref="VaultReadStatus.Unreadable"/>, and is set aside by
    /// renaming its account to <c>MasterKey.corrupt-&lt;time&gt;</c>.
    /// <para>Function signatures and constants from Apple's Security and Core Foundation documentation.</para>
    /// </summary>
    [SupportedOSPlatform("macos")]
    internal sealed class MacKeychainMasterKeyVault : IMasterKeyVault
    {
        private const string SecurityLibrary = "/System/Library/Frameworks/Security.framework/Security";
        private const string CoreFoundationLibrary = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const uint KCFStringEncodingUtf8 = 0x08000100;

        private const int ErrSecSuccess = 0;
        private const int ErrSecItemNotFound = -25300;
        private const int ErrSecUserCanceled = -128;
        private const int ErrSecAuthFailed = -25293;
        private const int ErrSecInteractionNotAllowed = -25308;

        private const string Account = "MasterKey";

        private readonly string _service;

        public MacKeychainMasterKeyVault(string service) => _service = service;

        public string Name => "the macOS Keychain";

        public VaultReadStatus TryRead(out byte[] key, out string? error)
        {
            key = Array.Empty<byte>();
            error = null;
            if (!Symbols.TryLoad(out var symbols, out error)) return VaultReadStatus.Unavailable;
            using var cf = new CfScope();
            IntPtr query = cf.Dictionary(symbols,
                (symbols.SecClass, symbols.SecClassGenericPassword),
                (symbols.SecAttrService, cf.String(_service)),
                (symbols.SecAttrAccount, cf.String(Account)),
                (symbols.SecReturnData, symbols.CFBooleanTrue),
                (symbols.SecMatchLimit, symbols.SecMatchLimitOne));
            int status = SecItemCopyMatching(query, out IntPtr result);
            if (status == ErrSecItemNotFound) return VaultReadStatus.NotFound;
            if (status != ErrSecSuccess)
            {
                error = $"SecItemCopyMatching returned {status.ToString(CultureInfo.InvariantCulture)}";
                // Access refused, or the Keychain locked with no way to ask: the item is there and may be fine, so this
                // session makes no key and moves nothing.
                if (status == ErrSecUserCanceled) error = "access was denied (errSecUserCanceled, -128)";
                else if (status == ErrSecInteractionNotAllowed) error = "the Keychain can't ask for access now (errSecInteractionNotAllowed, -25308)";
                else if (status == ErrSecAuthFailed) error = "the Keychain could not be unlocked (errSecAuthFailed, -25293)";
                return status is ErrSecUserCanceled or ErrSecAuthFailed or ErrSecInteractionNotAllowed
                    ? VaultReadStatus.Refused
                    : VaultReadStatus.Unavailable;
            }
            cf.Own(result);
            int length = (int)CFDataGetLength(result);
            var text = new byte[length];
            Marshal.Copy(CFDataGetBytePtr(result), text, 0, length);
            byte[]? decoded = MasterKeyText.TryDecode(Encoding.ASCII.GetString(text));
            Array.Clear(text);
            if (decoded == null)
            {
                error = "the Keychain item is not a GordianXI master key";
                return VaultReadStatus.Unreadable;
            }
            key = decoded;
            return VaultReadStatus.Found;
        }

        public bool TryWrite(byte[] key, out string? error)
        {
            error = null;
            if (!Symbols.TryLoad(out var symbols, out error)) return false;
            using var cf = new CfScope();
            byte[] text = MasterKeyText.EncodeUtf8(key);
            IntPtr data = cf.Own(CFDataCreate(IntPtr.Zero, text, text.Length));
            Array.Clear(text);
            IntPtr item = cf.Dictionary(symbols,
                (symbols.SecClass, symbols.SecClassGenericPassword),
                (symbols.SecAttrService, cf.String(_service)),
                (symbols.SecAttrAccount, cf.String(Account)),
                (symbols.SecAttrLabel, cf.String("GordianXI profile master key")),
                (symbols.SecValueData, data));
            int status = SecItemAdd(item, IntPtr.Zero);
            if (status == ErrSecSuccess) return true;
            error = $"SecItemAdd returned {status.ToString(CultureInfo.InvariantCulture)}";
            return false;
        }

        public bool TryQuarantine(out string? keptAs)
        {
            keptAs = null;
            if (!Symbols.TryLoad(out var symbols, out _)) return false;
            using var cf = new CfScope();
            string renamed = $"{Account}.corrupt-{DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}";
            IntPtr query = cf.Dictionary(symbols,
                (symbols.SecClass, symbols.SecClassGenericPassword),
                (symbols.SecAttrService, cf.String(_service)),
                (symbols.SecAttrAccount, cf.String(Account)));
            IntPtr changes = cf.Dictionary(symbols, (symbols.SecAttrAccount, cf.String(renamed)));
            if (SecItemUpdate(query, changes) != ErrSecSuccess) return false;
            keptAs = $"Keychain item '{_service}' / '{renamed}'";
            return true;
        }

        /// <summary>The Security and Core Foundation constants, read once from the frameworks' exported globals.</summary>
        private sealed class Symbols
        {
            private static Symbols? s_loaded;
            private static string? s_error;
            private static bool s_tried;
            private static readonly object Sync = new();

            public IntPtr SecClass, SecClassGenericPassword, SecAttrService, SecAttrAccount, SecAttrLabel, SecValueData;
            public IntPtr SecReturnData, SecMatchLimit, SecMatchLimitOne, CFBooleanTrue;
            public IntPtr KeyCallBacks, ValueCallBacks;

            public static bool TryLoad(out Symbols symbols, out string? error)
            {
                lock (Sync)
                {
                    if (!s_tried)
                    {
                        s_tried = true;
                        try
                        {
                            s_loaded = Load();
                        }
                        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                        {
                            s_error = $"Security.framework could not be loaded: {ex.Message}";
                        }
                    }
                    symbols = s_loaded!;
                    error = s_error;
                    return s_loaded != null;
                }
            }

            private static Symbols Load()
            {
                IntPtr security = NativeLibrary.Load(SecurityLibrary);
                IntPtr coreFoundation = NativeLibrary.Load(CoreFoundationLibrary);
                IntPtr Global(IntPtr library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
                return new Symbols
                {
                    SecClass = Global(security, "kSecClass"),
                    SecClassGenericPassword = Global(security, "kSecClassGenericPassword"),
                    SecAttrService = Global(security, "kSecAttrService"),
                    SecAttrAccount = Global(security, "kSecAttrAccount"),
                    SecAttrLabel = Global(security, "kSecAttrLabel"),
                    SecValueData = Global(security, "kSecValueData"),
                    SecReturnData = Global(security, "kSecReturnData"),
                    SecMatchLimit = Global(security, "kSecMatchLimit"),
                    SecMatchLimitOne = Global(security, "kSecMatchLimitOne"),
                    CFBooleanTrue = Global(coreFoundation, "kCFBooleanTrue"),
                    // The callback structs themselves, not pointers stored in them.
                    KeyCallBacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks"),
                    ValueCallBacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks"),
                };
            }
        }

        /// <summary>Releases every Core Foundation object it made or was handed.</summary>
        private sealed class CfScope : IDisposable
        {
            private readonly List<IntPtr> _owned = new();

            public IntPtr Own(IntPtr cf)
            {
                if (cf != IntPtr.Zero) _owned.Add(cf);
                return cf;
            }

            public IntPtr String(string value)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(value + "\0");
                return Own(CFStringCreateWithCString(IntPtr.Zero, utf8, KCFStringEncodingUtf8));
            }

            public IntPtr Dictionary(Symbols symbols, params (IntPtr Key, IntPtr Value)[] pairs)
            {
                var keys = new IntPtr[pairs.Length];
                var values = new IntPtr[pairs.Length];
                for (int i = 0; i < pairs.Length; i++) (keys[i], values[i]) = pairs[i];
                return Own(CFDictionaryCreate(IntPtr.Zero, keys, values, pairs.Length, symbols.KeyCallBacks, symbols.ValueCallBacks));
            }

            public void Dispose()
            {
                for (int i = _owned.Count - 1; i >= 0; i--) CFRelease(_owned[i]);
                _owned.Clear();
            }
        }

        [DllImport(SecurityLibrary)]
        private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

        [DllImport(SecurityLibrary)]
        private static extern int SecItemAdd(IntPtr attributes, IntPtr result);

        [DllImport(SecurityLibrary)]
        private static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

        [DllImport(CoreFoundationLibrary)]
        private static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint numValues, IntPtr keyCallBacks, IntPtr valueCallBacks);

        [DllImport(CoreFoundationLibrary)]
        private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, byte[] cString, uint encoding);

        [DllImport(CoreFoundationLibrary)]
        private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

        [DllImport(CoreFoundationLibrary)]
        private static extern nint CFDataGetLength(IntPtr data);

        [DllImport(CoreFoundationLibrary)]
        private static extern IntPtr CFDataGetBytePtr(IntPtr data);

        [DllImport(CoreFoundationLibrary)]
        private static extern void CFRelease(IntPtr cf);
    }
}
