using Avalonia.Controls.Primitives;
using System.Runtime.CompilerServices;
using Avalonia.LogicalTree;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ExcaliburStudio;

internal static class Localization
{
    static string Preference => ExcaliburFolders.StudioFile("language.txt");
    static readonly Lazy<IReadOnlyDictionary<string, string>> Russian = new(() =>
    {
        using var resource = typeof(Localization).Assembly.GetManifestResourceStream("Excalibur.Language.ru")
            ?? throw new InvalidOperationException("The Russian translation is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(resource)
            ?? throw new InvalidOperationException("The Russian translation is invalid.");
    });

    public static bool IsRussian { get; private set; } = ReadPreference();

    static bool ReadPreference()
    {
        try { return File.Exists(Preference) && File.ReadAllText(Preference).Trim() == "ru"; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    sealed record Message(string Key, object?[]? Arguments, bool Uppercase = false);
    static readonly ConditionalWeakTable<string, Message> Messages = new();

    static string Render(Message message)
    {
        var value = IsRussian && Russian.Value.TryGetValue(message.Key, out var ru) ? ru : message.Key;
        if (message.Arguments != null)
            value = string.Format(CultureInfo.CurrentCulture, value, message.Arguments.Select(arg =>
                arg is string text ? Translate(text) : arg).ToArray());
        if (message.Uppercase) value = value.ToUpperInvariant();
        if (value.Length == 0) return value;
        var result = new string(value.AsSpan());
        Messages.Add(result, message);
        return result;
    }

    public static string Text(string message) => Render(new Message(message, null));
    public static string Heading(string value) => Messages.TryGetValue(value, out var message)
        ? Render(message with { Uppercase = true }) : value.ToUpperInvariant();

    public static string Format(FormattableString message) => Render(new Message(message.Format, message.GetArguments()));
    static string Translate(string value) => Messages.TryGetValue(value, out var message) ? Render(message) : value;

    public static void Refresh(Control root)
    {
        foreach (var control in root.GetLogicalDescendants().OfType<Control>().Prepend(root).ToArray())
        {
            if (control is TextBlock block && block.Text is string text) block.Text = Translate(text);
            if (control is ContentControl content && content.Content is string label) content.Content = Translate(label);
            if (control is HeaderedContentControl header && header.Header is string caption) header.Header = Translate(caption);
            if (control is TextBox box && box.PlaceholderText is string hint) box.PlaceholderText = Translate(hint);
            if (ToolTip.GetTip(control) is string tip) ToolTip.SetTip(control, Translate(tip));
        }
    }

    public static Control Selector(Window window, Func<bool>? canSwitch = null)
    {
        var language = new ComboBox
        {
            ItemsSource = new[] { "English", "Русский" },
            SelectedIndex = IsRussian ? 1 : 0,
            MinWidth = 106,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        ToolTip.SetTip(language, Text("Interface language"));
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedIndex < 0 || (language.SelectedIndex == 1) == IsRussian) return;
            if (canSwitch?.Invoke() == false) { language.SelectedIndex = IsRussian ? 1 : 0; return; }
            var russian = language.SelectedIndex == 1;
            try
            {
                Directory.CreateDirectory(ExcaliburFolders.Studio);
                File.WriteAllText(Preference, russian ? "ru" : "en");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                language.SelectedIndex = IsRussian ? 1 : 0;
                return;
            }
            IsRussian = russian;
            if (window is MainWindow main) main.RefreshLanguage();
            else Refresh(window);
        };
        return language;
    }

    public static Control WithSelector(Window window, Control content, Func<bool>? canSwitch = null)
    {
        var selector = Selector(window, canSwitch);
        selector.Margin = new Thickness(0, 14, 18, 0);
        return new Panel { Children = { content, selector } };
    }

}
