using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Text;

namespace PetitPlanetFpsUnlocker;

internal sealed record LogRow(string Source, string Date, string Version, string Level, string Text)
{
    internal bool IsNotice { get; init; }
    internal string NoticeKey { get; init; }
    internal string SafeCategory { get; init; }
    internal string SafeBody { get; init; }
    public override string ToString() => Text;

    internal string FormatLocalized(Func<string, string> translate = null)
    {
        string T(string key) => translate == null ? key : translate(key);
        string src = T(Source);
        if (IsNotice)
        {
            string note = T(NoticeKey ?? "");
            return src == Source && note == NoticeKey ? Text : src + " · " + note;
        }
        if (SafeCategory != null && SafeBody != null)
        {
            string cat = SafeCategory == "[已隐藏]" ? T("[已隐藏]") : SafeCategory;
            string body = SafeBody;
            if (body.EndsWith("[已隐藏]", StringComparison.Ordinal))
            {
                string hidden = T("[已隐藏]");
                if (hidden != "[已隐藏]") body = body[..^"[已隐藏]".Length] + hidden;
            }
            if (src == Source && cat == SafeCategory && body == SafeBody) return Text;
            return $"{src}  {Date}  {Version}  {Level}  {cat}  {body}";
        }
        return Text;
    }

    internal string MatchText(string level, string date, string version, string query, Func<string, string> translate = null, string cachedDisplay = null)
    {
        if ((level.Length != 0 && Level != level) || !Date.StartsWith(date, StringComparison.Ordinal) ||
            !Version.Contains(version, StringComparison.OrdinalIgnoreCase)) return null;
        string display = cachedDisplay ?? FormatLocalized(translate);
        return query.Length == 0 || Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (!ReferenceEquals(display, Text) && display.Contains(query, StringComparison.OrdinalIgnoreCase))
            ? display : null;
    }
}

// Thin C# adapter backed by Rust `petit_planet_core.dll` (`pp_log_*`).
internal static class LogReader
{
    internal static string Clean(string input) => Clean(input, null);

    internal static string Clean(string input, string _user)
    {
        if (string.IsNullOrEmpty(input)) return "[已隐藏]";
        var utf8 = NativeCore.ToUtf8Null(input);
        int st = NativeCore.CallUtf8((byte[] b, uint c, out uint l) =>
            NativeCore.pp_log_clean_body(utf8, b, c, out l), out string res, Math.Max(256, utf8.Length + 64));
        return st == NativeCore.PP_OK ? res : "[已隐藏]";
    }

    // Adjacent rows usually share source, version, level and category. Avoid
    // a process-wide intern table, especially for user-controlled content.
    private static string Reuse(ReadOnlySpan<char> value, ref string previous)
    {
        if (value.SequenceEqual(previous.AsSpan())) return previous;
        return previous = value.ToString();
    }

    internal const int InitialCapacity = 64 * 1024;

    internal static List<LogRow> Load(string path, int source, CancellationToken token) =>
        Load(path, source, token, null, InitialCapacity, out _);

    // Keep just a bounded size hint across refreshes. Still read and sanitize both files
    // on every request, even after an in-place rewrite with identical size and timestamp.
    internal static List<LogRow> Load(string path, int source, CancellationToken token,
        IReadOnlyList<LogRow> previous, int capacity, out int nextCapacity)
    {
        token.ThrowIfCancellationRequested();
        var pathUtf8 = NativeCore.ToUtf8Null(path ?? string.Empty);
        const int maxHint = 2 * 1024 * 1024;
        uint used = 0;
        int st = NativeCore.CallUtf8Buffer((byte[] b, uint c, out uint l) =>
        {
            token.ThrowIfCancellationRequested();
            int result = NativeCore.pp_log_load_rows(pathUtf8, (uint)Math.Max(0, source), b, c, out l);
            used = l;
            return result;
        }, (b, len) =>
        {
            token.ThrowIfCancellationRequested();
            return len == 0 ? new List<LogRow>() : Parse(b.AsSpan(0, checked((int)len)), previous, token);
        },
            out List<LogRow> rows, Math.Clamp(capacity, InitialCapacity, maxHint));
        // A second growth race is a failed refresh. Keep the last verified UI rows.
        if (st != NativeCore.PP_OK) throw new IOException("pp_log_load_rows failed: " + st);
        nextCapacity = used < maxHint
            ? Math.Max(InitialCapacity, (int)used + 1) : InitialCapacity;
        return rows;
    }

    private static List<LogRow> Parse(ReadOnlySpan<byte> wire, IReadOnlyList<LogRow> previous, CancellationToken token)
    {
        var rows = new List<LogRow>(previous?.Count ?? 0);
        string sourceLabel = "", version = "", level = "", category = "";
        Span<Range> parts = stackalloc Range[8];
        // Avoid one large UTF-16 string per refresh. Only longer rows need a temporary string.
        Span<char> scratch = stackalloc char[512];
        foreach (Range range in wire.Split((byte)'\n'))
        {
            var bytes = wire[range];
            if (bytes.IsEmpty) continue;
            token.ThrowIfCancellationRequested();
            ReadOnlySpan<char> line = bytes.Length <= scratch.Length
                ? scratch[..Encoding.UTF8.GetChars(bytes, scratch)]
                : Encoding.UTF8.GetString(bytes).AsSpan();
            int count = line.Split(parts, '\t');
            var old = previous != null && rows.Count < previous.Count ? previous[rows.Count] : null;
            if (count == 3 && line[parts[0]].SequenceEqual("N"))
            {
                if (old is { IsNotice: true } && line[parts[1]].SequenceEqual(old.Source) &&
                    line[parts[2]].SequenceEqual(old.NoticeKey))
                {
                    rows.Add(old);
                    continue;
                }
                string src = Reuse(line[parts[1]], ref sourceLabel);
                string note = line[parts[2]].ToString();
                rows.Add(new LogRow(src, "", "", "", src + " · " + note) { IsNotice = true, NoticeKey = note });
            }
            else if (count == 7 && line[parts[0]].SequenceEqual("R"))
            {
                if (old is { IsNotice: false } && line[parts[1]].SequenceEqual(old.Source) &&
                    line[parts[2]].SequenceEqual(old.Date) && line[parts[3]].SequenceEqual(old.Version) &&
                    line[parts[4]].SequenceEqual(old.Level) && line[parts[5]].SequenceEqual(old.SafeCategory) &&
                    line[parts[6]].SequenceEqual(old.SafeBody))
                {
                    rows.Add(old);
                    continue;
                }
                string src = Reuse(line[parts[1]], ref sourceLabel), date = line[parts[2]].ToString();
                string ver = Reuse(line[parts[3]], ref version), lvl = Reuse(line[parts[4]], ref level);
                string cat = Reuse(line[parts[5]], ref category), body = line[parts[6]].ToString();
                rows.Add(new LogRow(src, date, ver, lvl, $"{src}  {date}  {ver}  {lvl}  {cat}  {body}")
                {
                    SafeCategory = cat,
                    SafeBody = body
                });
            }
        }
        return rows;
    }

    internal static void Export(string file, string log, string text)
    {
        var errBuf = new byte[1024];
        int st = NativeCore.pp_log_export_safe(
            NativeCore.ToUtf8Null(file ?? string.Empty),
            NativeCore.ToUtf8Null(log ?? string.Empty),
            NativeCore.ToUtf8Null(text ?? string.Empty),
            errBuf, (uint)errBuf.Length, out uint errLen);
        if (st != NativeCore.PP_OK)
        {
            string msg = errLen > 0 ? NativeCore.DecodeUtf8(errBuf, errLen) : "导出日志失败。";
            throw new IOException(msg);
        }
    }
}
