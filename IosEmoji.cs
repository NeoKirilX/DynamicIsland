using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

static class IosEmoji
{
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(6) };
    static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DynamicIsland", "Cache", "Emoji");
    static readonly ConcurrentDictionary<string, ImageSource?> Memory = new();
    static readonly ConcurrentDictionary<string, byte> Pending = new();

    public static bool IsEmoji(string grapheme)
    {
        if (string.IsNullOrEmpty(grapheme)) return false;
        foreach (Rune r in grapheme.EnumerateRunes())
        {
            int v = r.Value;
            if (v >= 0x1F000
                || (v >= 0x2600 && v <= 0x27BF)
                || (v >= 0x231A && v <= 0x23FF)
                || v is 0x2B50 or 0x2B55 or 0x2934 or 0x2935 or 0x3030 or 0x303D or 0x3297 or 0x3299 or 0x20E3 or 0xFE0F)
                return true;
        }
        return false;
    }

    public static bool ContainsEmoji(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var en = StringInfo.GetTextElementEnumerator(text);
        while (en.MoveNext())
        {
            if (IsEmoji(en.GetTextElement())) return true;
        }
        return false;
    }

    static (string Primary, string Fallback) Keys(string grapheme)
    {
        var primary = new List<string>();
        var full = new List<string>();
        foreach (Rune r in grapheme.EnumerateRunes())
        {
            string hex = r.Value.ToString("x");
            full.Add(hex);
            if (r.Value != 0xFE0F) primary.Add(hex);
        }
        string p = string.Join("-", primary.Count > 0 ? primary : full);
        string f = string.Join("-", full);
        return (p, f);
    }

    public static ImageSource? Get(string grapheme, Action? onReady = null)
    {
        (string key, string fallbackKey) = Keys(grapheme);
        if (Memory.TryGetValue(key, out ImageSource? cached)) return cached;

        try
        {
            string path = Path.Combine(CacheDir, key + ".png");
            if (File.Exists(path))
            {
                ImageSource? img = LoadFromBytes(File.ReadAllBytes(path));
                Memory[key] = img;
                return img;
            }
        }
        catch { }

        if (Pending.TryAdd(key, 1))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    Directory.CreateDirectory(CacheDir);
                    byte[]? bytes = await TryDownloadAsync(key);
                    if (bytes == null && fallbackKey != key) bytes = await TryDownloadAsync(fallbackKey);
                    if (bytes != null && bytes.Length > 0)
                    {
                        try { await File.WriteAllBytesAsync(Path.Combine(CacheDir, key + ".png"), bytes); } catch { }
                        ImageSource? img = LoadFromBytes(bytes);
                        Memory[key] = img;
                        if (img != null && onReady != null)
                        {
                            Application.Current?.Dispatcher.BeginInvoke(onReady);
                        }
                    }
                    else
                    {
                        Memory[key] = null;
                    }
                }
                catch
                {
                    Memory[key] = null;
                }
                finally
                {
                    Pending.TryRemove(key, out _);
                }
            });
        }

        return null;
    }

    public static void SetText(TextBlock tb, string text)
    {
        tb.Tag = text;
        if (!ContainsEmoji(text))
        {
            tb.Text = text;
            return;
        }
        tb.Inlines.Clear();
        var plain = new StringBuilder();
        var en = StringInfo.GetTextElementEnumerator(text);
        while (en.MoveNext())
        {
            string g = en.GetTextElement();
            if (IsEmoji(g))
            {
                if (plain.Length > 0)
                {
                    tb.Inlines.Add(new Run(plain.ToString()));
                    plain.Clear();
                }
                ImageSource? img = Get(g, () =>
                {
                    if (tb.Tag as string == text) SetText(tb, text);
                });
                if (img != null)
                {
                    double side = Math.Max(tb.FontSize * 1.12, 12);
                    var image = new Image
                    {
                        Source = img,
                        Width = side,
                        Height = side,
                        Stretch = Stretch.Uniform,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, -2),
                    };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    tb.Inlines.Add(new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center });
                }
                else
                {
                    tb.Inlines.Add(new Run(g));
                }
            }
            else
            {
                plain.Append(g);
            }
        }
        if (plain.Length > 0) tb.Inlines.Add(new Run(plain.ToString()));
    }

    static async Task<byte[]?> TryDownloadAsync(string key)
    {
        try
        {
            string url = $"https://cdn.jsdelivr.net/npm/emoji-datasource-apple@15.1.2/img/apple/64/{key}.png";
            using var resp = await Client.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsByteArrayAsync();
        }
        catch
        {
            return null;
        }
    }

    static ImageSource? LoadFromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
