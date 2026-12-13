// src/Gordian.Engine/Macros/MacroStore.cs
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network;

namespace Gordian.Engine.Macros
{
    /// <summary>
    /// GordianXI's own copy of a character's macros, kept client-side per character as retail keeps its <c>mcr*.dat</c> in
    /// the character's <c>USER</c> folder: <c>macros.json</c> in the character's <see cref="CharacterConfigStorage"/> folder
    /// (#639), saved on every change. Only books, sets and macros that hold something are written. The retail files are never
    /// written; <c>/importretail &lt;folder&gt; macros</c> copies them in (<see cref="RetailMacroFiles"/>). A line's auto-translate
    /// phrases (#388) are kept beside its text: the text holds each phrase's label and <c>Phrases</c> lists where each label is
    /// and its code, so files from before (no <c>Phrases</c>) load unchanged.
    /// </summary>
    public static class MacroStore
    {
        /// <summary>The macros file in the character's folder, and the flat <c>macros</c> folder older builds used.</summary>
        public static readonly CharacterConfigFile ConfigFile = new("macros.json", "macros");

        private static readonly ConcurrentDictionary<string, MacroLibrary> Libraries = new(StringComparer.OrdinalIgnoreCase);

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        /// <summary>The library of the character <paramref name="key"/> names (loaded once, saved on change).</summary>
        public static MacroLibrary GetForCharacter(CharacterFolderKey key)
        {
            return Libraries.GetOrAdd(CharacterConfigStorage.GetDirectory(key), _ =>
            {
                string path = CharacterConfigStorage.Resolve(ConfigFile, key);
                var library = LoadOrEmpty(path);
                library.Changed += () =>
                {
                    try
                    {
                        Save(library, path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        GordianLog.Warn(LogCategories.Macro, $"Could not save the macros '{path}': {ex.Message}");
                    }
                };
                return library;
            });
        }

        public static MacroLibrary LoadOrEmpty(string path)
        {
            var library = new MacroLibrary();
            if (!File.Exists(path)) return library;
            try
            {
                var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), JsonOptions);
                if (document != null) Apply(document, library);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                GordianLog.Warn(LogCategories.Macro, $"Could not read the macros '{path}': {ex.Message}");
            }
            return library;
        }

        public static void Save(MacroLibrary library, string path)
        {
            ArgumentNullException.ThrowIfNull(library);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(ToDocument(library), JsonOptions);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }

        /// <summary>Serializes a library to the store's JSON (for tests and the save).</summary>
        public static string ToJson(MacroLibrary library) => JsonSerializer.Serialize(ToDocument(library), JsonOptions);

        /// <summary>Loads a library from the store's JSON.</summary>
        public static MacroLibrary FromJson(string json)
        {
            var library = new MacroLibrary();
            var document = JsonSerializer.Deserialize<Document>(json, JsonOptions);
            if (document != null) Apply(document, library);
            return library;
        }

        private static Document ToDocument(MacroLibrary library)
        {
            var document = new Document { Book = library.CurrentBook + 1, Set = library.CurrentSet + 1 };
            for (int b = 0; b < MacroLibrary.BookCount; b++)
            {
                var (title, sets) = library.GetBook(b);
                BookDocument? book = title.Length > 0 ? new BookDocument { Number = b + 1, Title = title } : null;
                for (int s = 0; s < sets.Length; s++)
                {
                    SetDocument? set = null;
                    for (int m = 0; m < sets[s].Length; m++)
                    {
                        var macro = sets[s][m];
                        if (macro.IsEmpty) continue;
                        set ??= new SetDocument { Number = s + 1 };
                        var lines = new List<string>(macro.Lines);
                        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
                        List<PhraseDocument>? phrases = null;
                        for (int l = 0; l < macro.RichLines.Count; l++)
                        {
                            foreach (var phrase in macro.RichLines[l].Phrases)
                            {
                                (phrases ??= new()).Add(new PhraseDocument
                                {
                                    Line = l + 1,
                                    Start = phrase.Start,
                                    Length = phrase.Length,
                                    Code = FormatCode(phrase.Key),
                                });
                            }
                        }
                        set.Macros.Add(new MacroDocument
                        {
                            Key = MacroLibrary.KeyLabel(m < MacroLibrary.KeysPerPalette ? MacroPalette.Ctrl : MacroPalette.Alt, m % MacroLibrary.KeysPerPalette),
                            Title = macro.Title.Length > 0 ? macro.Title : null,
                            Lines = lines,
                            Phrases = phrases,
                        });
                    }
                    if (set == null) continue;
                    book ??= new BookDocument { Number = b + 1 };
                    book.Sets.Add(set);
                }
                if (book != null) document.Books.Add(book);
            }
            return document;
        }

        private static void Apply(Document document, MacroLibrary library)
        {
            var sets = new Macro[MacroLibrary.BookCount * MacroLibrary.SetsPerBook][];
            var titles = new string?[MacroLibrary.BookCount];
            foreach (var book in document.Books)
            {
                int b = book.Number - 1;
                if (b is < 0 or >= MacroLibrary.BookCount) continue;
                titles[b] = book.Title;
                foreach (var set in book.Sets)
                {
                    int s = set.Number - 1;
                    if (s is < 0 or >= MacroLibrary.SetsPerBook) continue;
                    var macros = new Macro[MacroLibrary.MacrosPerSet];
                    foreach (var macro in set.Macros)
                    {
                        if (!TryParseKey(macro.Key, out int index)) continue;
                        macros[index] = new Macro(macro.Title, RichLines(macro));
                    }
                    sets[b * MacroLibrary.SetsPerBook + s] = macros;
                }
            }
            library.ReplaceAll(sets, titles, document.Book - 1, document.Set - 1);
        }

        /// <summary>
        /// A stored macro's lines with their phrases. A phrase that does not fit its line, overlaps another or has a code a chat
        /// line cannot carry is dropped and its label stays as plain text (a hand-edited file); a file without phrases (every
        /// file before #388) loads as plain lines.
        /// </summary>
        private static ChatText?[] RichLines(MacroDocument macro)
        {
            var lines = new ChatText?[MacroLibrary.LinesPerMacro];
            for (int l = 0; l < lines.Length && l < macro.Lines.Count; l++)
            {
                string text = macro.Lines[l] ?? string.Empty;
                var spans = new List<ChatPhraseSpan>();
                if (macro.Phrases != null)
                {
                    foreach (var phrase in macro.Phrases)
                    {
                        if (phrase.Line != l + 1 || !TryParseCode(phrase.Code, out uint key)) continue;
                        spans.Add(new ChatPhraseSpan(phrase.Start, phrase.Length, key));
                    }
                }
                spans.Sort((a, b) => a.Start.CompareTo(b.Start));
                lines[l] = Build(text, spans);
            }
            return lines;

            static ChatText Build(string text, List<ChatPhraseSpan> spans)
            {
                var kept = new List<ChatPhraseSpan>(spans.Count);
                foreach (var span in spans)
                {
                    try
                    {
                        // Validates the span against the text and those kept before it.
                        _ = new ChatText(text, [.. kept, span]);
                        kept.Add(span);
                    }
                    catch (ArgumentException)
                    {
                        GordianLog.Warn(LogCategories.Macro, $"A stored auto-translate phrase in \"{text}\" is not valid; kept as plain text.");
                    }
                }
                return new ChatText(text, kept);
            }
        }

        /// <summary>A phrase's code as stored: its four middle bytes in wire order, as hex ("02021804" for <c>FD 02 02 18 04 FD</c>).</summary>
        public static string FormatCode(uint key)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, key);
            return Convert.ToHexString(bytes);
        }

        /// <summary>Reads <see cref="FormatCode"/>'s form back.</summary>
        public static bool TryParseCode(string? code, out uint key)
        {
            key = 0;
            if (code is not { Length: 8 }) return false;
            Span<byte> bytes = stackalloc byte[4];
            if (Convert.FromHexString(code, bytes, out _, out int written) != System.Buffers.OperationStatus.Done || written != 4) return false;
            key = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            return true;
        }

        /// <summary>"Ctrl1".."Ctrl0" and "Alt1".."Alt0" to the index in the set (0-19).</summary>
        private static bool TryParseKey(string? key, out int index)
        {
            index = -1;
            if (string.IsNullOrEmpty(key) || key.Length < 2) return false;
            char digit = key[^1];
            if (digit is < '0' or > '9') return false;
            int k = digit == '0' ? 9 : digit - '1';
            string palette = key[..^1];
            if (palette.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) index = k;
            else if (palette.Equals("Alt", StringComparison.OrdinalIgnoreCase)) index = MacroLibrary.KeysPerPalette + k;
            return index >= 0;
        }

        private sealed class Document
        {
            /// <summary>The current book, 1-40.</summary>
            public int Book { get; set; } = 1;

            /// <summary>The current set, 1-10.</summary>
            public int Set { get; set; } = 1;

            public List<BookDocument> Books { get; set; } = new();
        }

        private sealed class BookDocument
        {
            public int Number { get; set; }
            public string? Title { get; set; }
            public List<SetDocument> Sets { get; set; } = new();
        }

        private sealed class SetDocument
        {
            public int Number { get; set; }
            public List<MacroDocument> Macros { get; set; } = new();
        }

        private sealed class MacroDocument
        {
            public string Key { get; set; } = string.Empty;
            public string? Title { get; set; }
            public List<string> Lines { get; set; } = new();

            /// <summary>The lines' auto-translate phrases (#388); absent when there are none (and in files saved before).</summary>
            public List<PhraseDocument>? Phrases { get; set; }
        }

        /// <summary>
        /// One auto-translate phrase of a line: the line (1-6), where its label starts in the line's text and how long the label
        /// is (characters), and its code (<see cref="FormatCode"/>).
        /// </summary>
        private sealed class PhraseDocument
        {
            public int Line { get; set; }
            public int Start { get; set; }
            public int Length { get; set; }
            public string Code { get; set; } = string.Empty;
        }
    }
}
