// Copyright (C) 2026 Cubic Postcode
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace CursorSight.Core.Vision;

/// <summary>
/// Downloads one known file, after the user agreed: continues where it stopped, tries again when the connection drops, and
/// keeps the file only if it is exactly the one CursorSight was tested with.
/// </summary>
public static class VerifiedDownload
{
    private const int Tries = 6;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>How long to wait before trying again, and a silent connection counts as dropped after 30 times this.</summary>
    public static TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(2);

    /// <exception cref="IOException">The download failed for good; the message says why, for the user.</exception>
    public static async Task SaveAsync(Uri address, string file, long bytes, string sha256, IProgress<int> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Scheme != Uri.UriSchemeHttps && !address.IsLoopback) throw new ArgumentException("Only https.", nameof(address));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (File.Exists(file) && await HasHashAsync(file, sha256, ct).ConfigureAwait(false)) return;

        string part = file + ".part";
        for (int attempt = 1; ; attempt++)
        {
            long before = Length(part);
            try
            {
                await ContinueAsync(address, part, bytes, progress, ct).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (ex is HttpRequestException or HttpIOException or TimeoutException || (ex is IOException && ex is not DownloadGoneException && FreeEnough(part, bytes)))
            {
                // As long as something arrives, a slow or shaky connection may take as many tries as it needs.
                if (Length(part) > before) attempt = 0;
                if (attempt >= Tries) throw new IOException("The internet connection was lost. What is downloaded is kept, and the next try continues there.", ex);
                await Task.Delay(Pause * Math.Max(1, attempt), ct).ConfigureAwait(false);
            }
        }
        if (!await HasHashAsync(part, sha256, ct).ConfigureAwait(false))
        {
            File.Delete(part);
            throw new IOException("The download was damaged, so it was not used. Please try again.");
        }
        File.Move(part, file, overwrite: true);
    }

    private static async Task ContinueAsync(Uri address, string part, long bytes, IProgress<int> progress, CancellationToken ct)
    {
        long have = Length(part);
        if (have > bytes) { File.Delete(part); have = 0; }
        if (have == bytes) return;

        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quiet.CancelAfter(Pause * 30);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, quiet.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) throw new DownloadGoneException();
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.PartialContent) have = 0;

            await using Stream source = await response.Content.ReadAsStreamAsync(quiet.Token).ConfigureAwait(false);
            await using var target = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write);
            var buffer = new byte[1 << 17];
            int read;
            while ((read = await source.ReadAsync(buffer, quiet.Token).ConfigureAwait(false)) > 0)
            {
                have += read;
                if (have > bytes) throw new HttpIOException(HttpRequestError.InvalidResponse, "Longer than expected.");
                await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress.Report((int)(have * 100 / bytes));
                quiet.CancelAfter(Pause * 30);
            }
            if (have < bytes) throw new HttpIOException(HttpRequestError.ResponseEnded, "Shorter than expected.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    /// <summary>A write error on a full drive does not get better by trying again.</summary>
    private static bool FreeEnough(string part, long bytes)
    {
        double free = OllamaVisionService.FreeSpaceGb(Path.GetDirectoryName(part)!);
        return free < 0 || free * 1024 * 1024 * 1024 > bytes - Length(part);
    }

    private static long Length(string file) => File.Exists(file) ? new FileInfo(file).Length : 0;

    private static async Task<bool> HasHashAsync(string file, string sha256, CancellationToken ct)
    {
        await using FileStream stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class DownloadGoneException() : IOException("This version of Ollama can no longer be downloaded.");
}
