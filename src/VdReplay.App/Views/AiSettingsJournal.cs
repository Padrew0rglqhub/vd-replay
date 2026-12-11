using System.Windows;
using System.Windows.Controls;

namespace VdReplay.App.Views;

/// <summary>zębatka AI — sekcja AI journal: zrzuty wł./wył. z informacją o kosztach, profil współpracy (edycja, „Start over”), plik promptu.</summary>
internal sealed partial class AiSettingsView
{
    partial void BuildJournalPart()
    {
        _k.Section("AI journal");
        _k.Add(Text("Only with your own AI. Conversations about trades are billed to your account with your provider.", "MutedBrush", 11.5, new Thickness(0, 0, 0, 4)));
        _k.SwitchRow("AI reads screenshots", () => S.JournalReadsShots, v => S.JournalReadsShots = v);
        _k.Add(Text("Off: only the trade numbers and your text go to the AI. On: the entry/exit screenshots of the trade, resized to 1280 px — a picture costs far more tokens than text. Not every provider reads pictures.",
            "TextSoftBrush", 11.5, new Thickness(0, 0, 0, 6)));
        var cost = Text("", "MutedBrush", 11.5);
        _k.OnRefresh(() => cost.Text = S.JournalCostAccepted ? "Cost notice: accepted." : "Cost notice: shown when you first turn on the AI journal.");
        _k.Add(cost);

        _k.Section("Collaboration profile");
        _k.Add(Text("Written by the AI journal at the end of the first conversation (your style, expectations, the journaling model). It is sent with every trade conversation. Edit freely.",
            "MutedBrush", 11.5, new Thickness(0, 0, 0, 6)));
        var profile = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = _ai.Profile, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(4),
        };
        profile.LostFocus += (_, _) => { if (profile.Text.Trim() != _ai.Profile.Trim()) _ai.Profile = profile.Text; };
        _k.Add(profile);
        var empty = Text("Empty — the AI journal starts with getting to know you.", "MutedBrush", 11.5, new Thickness(0, 4, 0, 0));
        _k.OnRefresh(() => { if (!profile.IsKeyboardFocused) profile.Text = _ai.Profile; empty.Visibility = _ai.HasProfile ? Visibility.Collapsed : Visibility.Visible; });
        _k.Add(empty);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        btns.Children.Add(_k.ActionButton("Start over", () => { _ai.ResetOnboarding(); profile.Text = ""; _k.Refresh(); }));
        _k.Add(btns);

        _k.Section("Journal prompt");
        _k.Add(Text("The instructions for the AI journal live in a file you can edit: " + _ai.PromptPath, "MutedBrush", 11.5, new Thickness(0, 0, 0, 6)));
        var pb = new StackPanel { Orientation = Orientation.Horizontal };
        pb.Children.Add(_k.ActionButton("Open prompt file", () => { _ai.EnsurePrompt(); OpenFile(_ai.PromptPath); }));
        var restored = Text("", "AccentBrush", 11.5);
        restored.VerticalAlignment = VerticalAlignment.Center;
        pb.Children.Add(_k.ActionButton("Restore default", () => { _ai.RestorePrompt(); restored.Text = "Default prompt restored."; }));
        pb.Children.Add(restored);
        _k.Add(pb);
    }
}
