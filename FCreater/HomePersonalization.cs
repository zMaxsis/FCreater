using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private void ShowHomePersonalization(Form owner)
    {
        using (var dialog = new Form { Text = UiLanguage.Text("Персонализация FCreater"), ClientSize = new Size(575, 420),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.None,
            BackColor = Color.Black, ForeColor = Ink, Font = Font, Padding = new Padding(2), AutoScaleMode = AutoScaleMode.Dpi })
        using (var shell = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(20) })
        using (var tips = new ToolTip { AutoPopDelay = 16000 })
        {
            var title = new Label { Text = UiLanguage.Text("Персонализация FCreater"), Height = 44, Dock = DockStyle.Top,
                Font = UiFont(16, FontStyle.Bold), ForeColor = Ink };
            var styles = MakeDarkChoice(new object[] { UiLanguage.Text("Комбинированный фон"), UiLanguage.Text("Живые частицы"), UiLanguage.Text("Парящие документы"),
                "Aurora", UiLanguage.Text("Инженерная сетка"), UiLanguage.Text("Без анимации") });
            styles.SelectedIndex = (int)backdropStyle;
            var intensity = new TrackBar { Dock = DockStyle.Fill, Minimum = 0, Maximum = 100, TickStyle = TickStyle.None,
                SmallChange = 1, LargeChange = 10, Value = backdropIntensity, AccessibleName = UiLanguage.Text("Интенсивность эффектов") };
            var amount = new Label { Width = 48, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleRight, ForeColor = Ink };
            var slider = new Panel { Dock = DockStyle.Fill };
            slider.Controls.Add(intensity);
            slider.Controls.Add(amount);
            Action update = () =>
            {
                amount.Text = intensity.Value + "%";
                intensity.Enabled = styles.SelectedIndex != (int)BackdropStyle.Off;
            };
            intensity.ValueChanged += (s, e) => update();
            styles.SelectedIndexChanged += (s, e) => update();
            update();
            var cursor = HomeToggle(UiLanguage.Text("Реакция фона на курсор"), backdropParallax);
            var mascot = HomeToggle(UiLanguage.Text("Анимация маскота"), animateMascot);
            var pause = HomeToggle(UiLanguage.Text("Приостанавливать фон при открытии документа"), pauseBackdrop);
            tips.SetToolTip(pause, UiLanguage.Text("Продолжает фоновую анимацию с того же момента после возврата на стартовый экран."));
            var explanation = new Label { Dock = DockStyle.Bottom, Height = 56, ForeColor = Muted, Padding = new Padding(0, 9, 0, 0),
                Text = UiLanguage.Text("Рекомендуем 65% и комбинированный фон для широкого окна.") };
            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5 };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 37));
            for (int i = 0; i < 5; i++) rows.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
            AddSettingRow(rows, tips, explanation, UiLanguage.Text("Стиль фоновой анимации"), styles, 0,
                UiLanguage.Text("Комбинированный фон объединяет мягкое свечение, парящие документы, тонкую сетку и редкие частицы."));
            AddSettingRow(rows, tips, explanation, UiLanguage.Text("Интенсивность эффектов"), slider, 1,
                UiLanguage.Text("Регулирует яркость фона. Попробуйте 40% для едва заметного фона или 65% для мягкого свечения."));
            var options = new[] { cursor, mascot, pause };
            for (int i = 0; i < options.Length; i++)
            {
                rows.Controls.Add(options[i], 0, i + 2);
                rows.SetColumnSpan(options[i], 3);
            }
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 43, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var apply = WorkspaceButton(UiLanguage.Text("Применить"), () => dialog.DialogResult = DialogResult.OK);
            var cancel = WorkspaceButton(UiLanguage.Text("Отмена"), () => dialog.DialogResult = DialogResult.Cancel);
            var copy = WorkspaceButton(UiLanguage.Text("Скопировать настройки для Codex"), () =>
            {
                try
                {
                    Clipboard.SetText(UiLanguage.Text("Персонализация FCreater") + Environment.NewLine +
                        UiLanguage.Text("Стиль: ") + styles.SelectedItem + Environment.NewLine + UiLanguage.Text("Интенсивность: ") + intensity.Value + "%" +
                        Environment.NewLine + UiLanguage.Text("Курсор: ") + ToggleText(cursor) +
                        Environment.NewLine + UiLanguage.Text("Маскот: ") + ToggleText(mascot) +
                        Environment.NewLine + UiLanguage.Text("Пауза при чтении: ") + ToggleText(pause));
                    explanation.Text = UiLanguage.Text("Настройки скопированы.");
                }
                catch (System.Runtime.InteropServices.ExternalException) { explanation.Text = UiLanguage.Text("Буфер обмена занят. Попробуйте ещё раз."); }
            });
            footer.Controls.AddRange(new Control[] { apply, cancel, copy });
            dialog.AcceptButton = apply;
            dialog.CancelButton = cancel;
            shell.Controls.Add(rows);
            shell.Controls.Add(explanation);
            shell.Controls.Add(footer);
            shell.Controls.Add(title);
            dialog.Controls.Add(shell);
            if (dialog.ShowDialog(owner) != DialogResult.OK) return;
            backdropStyle = (BackdropStyle)styles.SelectedIndex;
            backdropIntensity = intensity.Value;
            backdropParallax = cursor.Checked;
            animateMascot = mascot.Checked;
            pauseBackdrop = pause.Checked;
            welcome.RefreshBackdrop();
            if (homePage != null) homePage.Invalidate();
            RefreshAssistantMotion();
            SaveReadingHistory();
        }
    }

    private static CheckBox HomeToggle(string title, bool value)
    { return new CheckBox { Text = title, Checked = value, Dock = DockStyle.Fill, ForeColor = Ink, FlatStyle = FlatStyle.Flat }; }

    private static string ToggleText(CheckBox option) { return option.Checked ? UiLanguage.Text("да") : UiLanguage.Text("нет"); }
}
