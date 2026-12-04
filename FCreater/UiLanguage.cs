using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

internal static class UiLanguage
{
    private static readonly Dictionary<string, string> EnglishText = new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> RussianText = new Dictionary<string, string>(StringComparer.Ordinal);
    internal static volatile bool English;

    static UiLanguage()
    {
        using (var stream = typeof(UiLanguage).Assembly.GetManifestResourceStream("English.tsv"))
        using (var reader = new StreamReader(stream))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int split = line.IndexOf('\t');
                if (split < 0) continue;
                string russian = line.Substring(0, split), english = line.Substring(split + 1);
                EnglishText.Add(russian, english);
                RussianText.Add(english, russian);
            }
        }
    }

    internal static string Text(string russian)
    { return Text(russian, English); }

    internal static string Text(string russian, bool english)
    { return english ? Translate(russian, EnglishText) : russian; }

    private static string Displayed(string value)
    { return Translate(value, English ? EnglishText : RussianText); }

    private static string Translate(string value, Dictionary<string, string> catalog)
    {
        string translated;
        return value != null && catalog.TryGetValue(value, out translated) ? translated : value;
    }

    internal static void Refresh(Control control)
    {
        if (!(control is TextBoxBase) && !(control is ListControl))
        {
            string caption = Displayed(control.Text);
            if (caption != control.Text) control.Text = caption;
        }
        if (control.AccessibleName != null) control.AccessibleName = Displayed(control.AccessibleName);
        if (control is ToolStrip strip)
            foreach (ToolStripItem item in strip.Items) Refresh(item);
        foreach (Control child in control.Controls) Refresh(child);
    }

    private static void Refresh(ToolStripItem item)
    {
        string hint = item.ToolTipText;
        if (!(item is ToolStripTextBox)) item.Text = Displayed(item.Text);
        string translated = Displayed(hint);
        if (translated != hint) item.ToolTipText = translated;
        if (item.AccessibleName != null) item.AccessibleName = Displayed(item.AccessibleName);
        if (item is ToolStripDropDownItem nested)
            foreach (ToolStripItem child in nested.DropDownItems) Refresh(child);
    }
}

internal sealed partial class Reader
{
    private ToolStripMenuItem languageCommand;
    private ContextMenuStrip languagePicker;

    private ToolStripItem[] LanguageChoices()
    {
        return new ToolStripItem[]
        {
            LanguageChoice("Русский", false),
            LanguageChoice("English", true)
        };
    }

    private ToolStripMenuItem LanguageChoice(string title, bool english)
    {
        var choice = new ToolStripMenuItem(title) { BackColor = Surface, ForeColor = Ink, Tag = english };
        choice.Click += (sender, e) => SetInterfaceLanguage(english);
        return choice;
    }

    private static void MarkSelectedLanguage(ToolStripItemCollection items)
    {
        foreach (ToolStripMenuItem choice in items) choice.Checked = (bool)choice.Tag == UiLanguage.English;
    }

    private void BuildLanguageCommand()
    {
        languageCommand = new ToolStripMenuItem(UiLanguage.Text("Язык интерфейса")) { BackColor = Surface, ForeColor = Ink };
        languageCommand.DropDownItems.AddRange(LanguageChoices());
        languageCommand.DropDownOpening += (sender, e) => MarkSelectedLanguage(languageCommand.DropDownItems);
        menu.DropDownItems.Add(languageCommand);
    }

    private void ShowLanguagePicker(Control owner)
    {
        if (languagePicker == null)
        {
            languagePicker = new ContextMenuStrip { Renderer = new DarkRenderer(), BackColor = Surface,
                ForeColor = Ink, Font = Font, ShowImageMargin = false, ShowCheckMargin = true };
            languagePicker.Items.AddRange(LanguageChoices());
        }
        MarkSelectedLanguage(languagePicker.Items);
        languagePicker.Show(owner, new System.Drawing.Point(0, owner.Height + 4));
    }

    private void SetInterfaceLanguage(bool english)
    {
        if (UiLanguage.English == english) return;
        UiLanguage.English = english;
        ApplyInterfaceLanguage();
        ScheduleReadingHistorySave();
    }

    private void ApplyInterfaceLanguage()
    {
        SuspendLayout();
        bar.SuspendLayout();
        drawing.SuspendLayout();
        navigation.SuspendLayout();
        assistant.SuspendLayout();
        try
        {
            UiLanguage.Refresh(windowHeader);
            UiLanguage.Refresh(bar);
            UiLanguage.Refresh(drawing);
            UiLanguage.Refresh(navigation);
            UiLanguage.Refresh(assistant);
            UiLanguage.Refresh(homePage);
            UiLanguage.Refresh(tabAddButton);
            if (tabMenu != null) UiLanguage.Refresh(tabMenu);
            UiLanguage.Refresh(readingModes);
            foreach (DocumentTabCard card in tabItems.Controls) card.RefreshLanguage();
            tabHints.SetToolTip(tabAddButton, UiLanguage.Text("Открыть файл в новой вкладке · Ctrl+O"));
            homePage.RefreshLanguage();
            assistantTitle.Text = UiLanguage.Text("Помощник FCreater");
            assistantGreeting.RefreshLanguage();
            RefreshAssistantLanguage();
            UpdateReadingMode();
            UpdateNavigationLanguage();
            if (document != null) countLabel.Text = UiLanguage.Text("из ") + document.Count;
            UpdateStatus();
        }
        finally
        {
            assistant.ResumeLayout(true);
            navigation.ResumeLayout(true);
            drawing.ResumeLayout(true);
            bar.ResumeLayout(true);
            ResumeLayout(true);
        }
    }
}
