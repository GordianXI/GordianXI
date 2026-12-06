// src/Gordian.Core/Profiles/KeyStorage/LibsecretMasterKeyVault.cs
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gordian.Core.Profiles.KeyStorage
{
    /// <summary>
    /// Linux: the master key in the desktop's Secret Service (GNOME Keyring, KWallet 5.97+, KeePassXC) through libsecret
    /// (#531), stored as 64 hex digits under the schema <c>net.gordianxi.MasterKey</c> with the attribute
    /// <c>application = GordianXI_MasterAppKey</c>, in the default collection. Only libsecret's non-variadic
    /// <c>secret_password_*v_sync</c> functions are called (variadic C functions can't be called reliably through
    /// P/Invoke), with the attributes in a GLib hash table. No <c>libsecret-1.so.0</c>, or no Secret Service on the
    /// session bus (a minimal window manager, SSH, a container), reads as <see cref="VaultReadStatus.Unavailable"/> and the
    /// key stays in the fallback file. An entry that is not a key can't be set aside here and is left alone.
    /// <para>
    /// A read first searches without unlocking (<c>secret_password_searchv_sync</c>, <c>SECRET_SEARCH_ALL</c>), which
    /// never prompts and finds a locked item too. No item: <see cref="VaultReadStatus.NotFound"/>, with no prompt. An item:
    /// the lookup, which may ask to unlock the keyring once; a cancelled prompt (gnome-keyring answers with no password
    /// and no error, ksecretd with an error) then reads as <see cref="VaultReadStatus.Refused"/>, so no new key is made
    /// and no second prompt follows (PR #830).
    /// </para>
    /// <para>Function signatures and the <c>SecretSchema</c> layout from the libsecret and GLib reference manuals.</para>
    /// </summary>
    [SupportedOSPlatform("linux")]
    internal sealed class LibsecretMasterKeyVault : IMasterKeyVault
    {
        private const string LibSecret = "libsecret-1.so.0";
        private const string LibGlib = "libglib-2.0.so.0";
        private const string LibGobject = "libgobject-2.0.so.0";
        private const string SchemaName = "net.gordianxi.MasterKey";
        private const string AttributeName = "application";

        /// <summary><c>SECRET_SEARCH_ALL</c> (1 &lt;&lt; 1): every matching item, locked ones included, without unlocking.</summary>
        private const int SecretSearchAll = 1 << 1;

        // struct SecretSchema { const gchar *name; SecretSchemaFlags flags; SecretSchemaAttribute attributes[32];
        //                       gint reserved; gpointer reserved1..reserved7; }
        // struct SecretSchemaAttribute { const gchar *name; SecretSchemaAttributeType type; }
        private const int SchemaAttributeCount = 32;
        private static readonly int AttributeSize = IntPtr.Size * 2; // pointer + enum, padded to pointer alignment
        private static readonly int SchemaAttributesOffset = IntPtr.Size * 2; // name + flags, padded
        private static readonly int SchemaSize = SchemaAttributesOffset + SchemaAttributeCount * AttributeSize + IntPtr.Size + 7 * IntPtr.Size;

        private readonly string _application;

        public LibsecretMasterKeyVault(string application) => _application = application;

        public string Name => "the Secret Service (libsecret)";

        public VaultReadStatus TryRead(out byte[] key, out string? error)
        {
            key = Array.Empty<byte>();
            if (!Glib.TryLoad(out error)) return VaultReadStatus.Unavailable;
            using var call = new Call(_application);
            IntPtr password;
            IntPtr gerror;
            try
            {
                // Is there an item at all? Searching without SECRET_SEARCH_UNLOCK never prompts and lists locked items too.
                IntPtr found = secret_password_searchv_sync(call.Schema, call.Attributes, SecretSearchAll, IntPtr.Zero, out gerror);
                if (gerror != IntPtr.Zero)
                {
                    if (found != IntPtr.Zero) Glib.FreeObjectList(found);
                    error = TakeError(gerror);
                    return VaultReadStatus.Unavailable;
                }
                if (found == IntPtr.Zero) return VaultReadStatus.NotFound;
                Glib.FreeObjectList(found);

                password = secret_password_lookupv_sync(call.Schema, call.Attributes, IntPtr.Zero, out gerror);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                error = $"{LibSecret} could not be loaded: {ex.Message}";
                return VaultReadStatus.Unavailable;
            }
            // The item exists, so a lookup that brings nothing back was refused: the unlock prompt cancelled.
            if (gerror != IntPtr.Zero)
            {
                error = $"the keyring is locked: {TakeError(gerror)}";
                return VaultReadStatus.Refused;
            }
            if (password == IntPtr.Zero)
            {
                error = "the keyring is locked and was not unlocked";
                return VaultReadStatus.Refused;
            }
            byte[]? decoded = MasterKeyText.TryDecode(Marshal.PtrToStringUTF8(password));
            secret_password_free(password);
            if (decoded == null)
            {
                error = "the Secret Service entry is not a GordianXI master key";
                return VaultReadStatus.Unreadable;
            }
            key = decoded;
            return VaultReadStatus.Found;
        }

        public bool TryWrite(byte[] key, out string? error)
        {
            if (!Glib.TryLoad(out error)) return false;
            using var call = new Call(_application);
            IntPtr label = Marshal.StringToCoTaskMemUTF8("GordianXI profile master key");
            IntPtr text = Marshal.StringToCoTaskMemUTF8(MasterKeyText.Encode(key));
            try
            {
                int stored = secret_password_storev_sync(call.Schema, call.Attributes, IntPtr.Zero, label, text, IntPtr.Zero, out IntPtr gerror);
                if (gerror != IntPtr.Zero)
                {
                    error = TakeError(gerror);
                    return false;
                }
                if (stored == 0) error = "secret_password_storev_sync failed";
                return stored != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                error = $"{LibSecret} could not be loaded: {ex.Message}";
                return false;
            }
            finally
            {
                Marshal.FreeCoTaskMem(label);
                ZeroAndFree(text);
            }
        }

        public bool TryQuarantine(out string? keptAs)
        {
            keptAs = null;
            return false;
        }

        /// <summary>The message of a <c>GError</c> (<c>{ GQuark domain; gint code; gchar *message; }</c>), freeing it.</summary>
        private static string TakeError(IntPtr gerror)
        {
            string message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(gerror, 8)) ?? "unknown error";
            g_error_free(gerror);
            return message;
        }

        private static void ZeroAndFree(IntPtr utf8)
        {
            int length = 0;
            while (Marshal.ReadByte(utf8, length) != 0) length++;
            for (int i = 0; i < length; i++) Marshal.WriteByte(utf8, i, 0);
            Marshal.FreeCoTaskMem(utf8);
        }

        /// <summary>The schema and the attribute table for one call, in unmanaged memory, freed on dispose.</summary>
        private sealed class Call : IDisposable
        {
            private readonly IntPtr _schemaName = Marshal.StringToCoTaskMemUTF8(SchemaName);
            private readonly IntPtr _attributeName = Marshal.StringToCoTaskMemUTF8(AttributeName);
            private readonly IntPtr _attributeValue;

            public IntPtr Schema { get; }
            public IntPtr Attributes { get; }

            public Call(string application)
            {
                _attributeValue = Marshal.StringToCoTaskMemUTF8(application);
                Schema = Marshal.AllocCoTaskMem(SchemaSize);
                for (int i = 0; i < SchemaSize; i++) Marshal.WriteByte(Schema, i, 0);
                Marshal.WriteIntPtr(Schema, 0, _schemaName);
                // flags = SECRET_SCHEMA_NONE (0); attributes[0] = { "application", SECRET_SCHEMA_ATTRIBUTE_STRING (0) };
                // the zeroed attributes[1] ends the list.
                Marshal.WriteIntPtr(Schema, SchemaAttributesOffset, _attributeName);
                Attributes = g_hash_table_new(Glib.StrHash, Glib.StrEqual);
                g_hash_table_insert(Attributes, _attributeName, _attributeValue);
            }

            public void Dispose()
            {
                g_hash_table_unref(Attributes);
                Marshal.FreeCoTaskMem(Schema);
                Marshal.FreeCoTaskMem(_schemaName);
                Marshal.FreeCoTaskMem(_attributeName);
                Marshal.FreeCoTaskMem(_attributeValue);
            }
        }

        /// <summary>GLib's string hash and equality functions, which the attribute table needs as function pointers.</summary>
        private static class Glib
        {
            private static readonly object Sync = new();
            private static bool s_tried;
            private static string? s_error;
            public static IntPtr StrHash;
            public static IntPtr StrEqual;
            private static IntPtr s_objectUnref;

            /// <summary>Frees a <c>GList</c> of GObjects (the search's <c>SecretRetrievable</c> items).</summary>
            public static void FreeObjectList(IntPtr list)
            {
                if (s_objectUnref != IntPtr.Zero) g_list_free_full(list, s_objectUnref);
                else g_list_free(list); // leaks the items, never crashes
            }

            public static bool TryLoad(out string? error)
            {
                lock (Sync)
                {
                    if (!s_tried)
                    {
                        s_tried = true;
                        if (!NativeLibrary.TryLoad(LibSecret, out _))
                        {
                            s_error = $"{LibSecret} is not installed";
                        }
                        else if (!NativeLibrary.TryLoad(LibGlib, out IntPtr glib)
                                 || !NativeLibrary.TryGetExport(glib, "g_str_hash", out StrHash)
                                 || !NativeLibrary.TryGetExport(glib, "g_str_equal", out StrEqual))
                        {
                            s_error = $"{LibGlib} could not be loaded";
                        }
                        else if (NativeLibrary.TryLoad(LibGobject, out IntPtr gobject))
                        {
                            NativeLibrary.TryGetExport(gobject, "g_object_unref", out s_objectUnref);
                        }
                    }
                    error = s_error;
                    return s_error == null;
                }
            }
        }

        [DllImport(LibSecret)]
        private static extern IntPtr secret_password_lookupv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

        [DllImport(LibSecret)]
        private static extern IntPtr secret_password_searchv_sync(IntPtr schema, IntPtr attributes, int flags, IntPtr cancellable, out IntPtr error);

        [DllImport(LibGlib)]
        private static extern void g_list_free_full(IntPtr list, IntPtr freeFunc);

        [DllImport(LibGlib)]
        private static extern void g_list_free(IntPtr list);

        [DllImport(LibSecret)]
        private static extern int secret_password_storev_sync(IntPtr schema, IntPtr attributes, IntPtr collection, IntPtr label, IntPtr password, IntPtr cancellable, out IntPtr error);

        [DllImport(LibSecret)]
        private static extern void secret_password_free(IntPtr password);

        [DllImport(LibGlib)]
        private static extern IntPtr g_hash_table_new(IntPtr hashFunc, IntPtr keyEqualFunc);

        [DllImport(LibGlib)]
        private static extern void g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);

        [DllImport(LibGlib)]
        private static extern void g_hash_table_unref(IntPtr table);

        [DllImport(LibGlib)]
        private static extern void g_error_free(IntPtr error);
    }
}
