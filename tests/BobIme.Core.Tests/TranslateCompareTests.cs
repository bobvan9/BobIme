using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using BobIme.Shell;
using BobIme.Shell.Translate;

namespace BobIme.Core.Tests;

/// <summary>
/// 翻译窗口的多引擎对照：四种引擎并列复选框（设置里的引擎默认勾上）、勾一个弹一个结果框并自动译一遍、
/// 多个结果框并排显示、逐框报错与复制、窗口宽度不够时自动加宽，以及设置与引擎枚举之间的换算。
/// </summary>
public class TranslateCompareTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void EngineChoices_MapSettingsAndExposeOrderedNames()
    {
        Assert.Equal(
            ["必应", "微软", "讯飞", "豆包"],
            TranslateEngineChoices.All.Select(item => item.ShortName).ToArray());
        Assert.Equal(
            ["必应网页翻译（免 Key）", "微软翻译（Azure）", "讯飞机器翻译（新）", "豆包（火山方舟）"],
            TranslateEngineChoices.All.Select(item => item.FullName).ToArray());

        Assert.Equal(
            TranslateChoice.Bing,
            TranslateEngineChoices.ChoiceOf(new AppSettings { TranslateEngine = TranslateEngine.LocalOcr, TranslateTextProvider = TranslateTextProvider.Bing }));
        Assert.Equal(
            TranslateChoice.Microsoft,
            TranslateEngineChoices.ChoiceOf(new AppSettings { TranslateEngine = TranslateEngine.LocalOcr, TranslateTextProvider = TranslateTextProvider.Microsoft }));
        Assert.Equal(
            TranslateChoice.Xfyun,
            TranslateEngineChoices.ChoiceOf(new AppSettings { TranslateEngine = TranslateEngine.LocalOcr, TranslateTextProvider = TranslateTextProvider.Xfyun }));
        Assert.Equal(
            TranslateChoice.Doubao,
            TranslateEngineChoices.ChoiceOf(new AppSettings { TranslateEngine = TranslateEngine.Doubao, TranslateTextProvider = TranslateTextProvider.Xfyun }));

        Assert.Equal(TranslateTextProvider.Bing, TranslateEngineChoices.ProviderOf(TranslateChoice.Bing));
        Assert.Equal(TranslateTextProvider.Microsoft, TranslateEngineChoices.ProviderOf(TranslateChoice.Microsoft));
        Assert.Equal(TranslateTextProvider.Xfyun, TranslateEngineChoices.ProviderOf(TranslateChoice.Xfyun));
        Assert.Null(TranslateEngineChoices.ProviderOf(TranslateChoice.Doubao));

        Assert.Equal("必应网页翻译", TranslateEngineChoices.CardTitle(TranslateChoice.Bing));
        Assert.Equal("微软翻译", TranslateEngineChoices.CardTitle(TranslateChoice.Microsoft));
        Assert.Equal("讯飞机器翻译", TranslateEngineChoices.CardTitle(TranslateChoice.Xfyun));
        Assert.Equal("豆包翻译", TranslateEngineChoices.CardTitle(TranslateChoice.Doubao));
    }

    [Fact]
    public void TranslateForm_InitialEngineChecked_ShowsFourParallelCheckboxesAndOneCard()
    {
        RunSta(() =>
        {
            var calls = new List<TranslateChoice>();
            using var form = NewForm(TranslateChoice.Xfyun, (choice, _, _, _, _) =>
            {
                calls.Add(choice);
                return Task.FromResult(new TranslateOutcome("", "en"));
            });
            ShowOffscreen(form);
            try
            {
                var entries = Entries(form);
                Assert.Equal(4, entries.Count);
                Assert.Equal(
                    [TranslateChoice.Bing, TranslateChoice.Microsoft, TranslateChoice.Xfyun, TranslateChoice.Doubao],
                    entries.Select(e => Entry<TranslateChoice>(e, "Choice")).ToArray());

                var checks = entries.Select(e => Entry<CheckBox>(e, "Check")).ToList();
                Assert.Equal(["必应", "微软", "讯飞", "豆包"], checks.Select(c => c.Text).ToArray());
                Assert.Equal([false, false, true, false], checks.Select(c => c.Checked).ToArray());

                // 四个复选框在同一行（同一个父面板），不是下拉框。
                Assert.Single(checks.Select(c => c.Parent).Distinct());
                Assert.IsNotType<ComboBox>(checks[0].Parent);

                // 只显示设置里那个引擎的结果框。
                Assert.False(Entry<Control>(entries[0], "Card").Visible);
                Assert.False(Entry<Control>(entries[1], "Card").Visible);
                Assert.True(Entry<Control>(entries[2], "Card").Visible);
                Assert.False(Entry<Control>(entries[3], "Card").Visible);
                Assert.Equal("讯飞机器翻译", Entry<Label>(entries[2], "Title").Text);
                Assert.Equal("译文会显示在这里", Entry<Label>(entries[2], "Hint").Text);
                Assert.False(Entry<RoundedButton>(entries[2], "Copy").Enabled);
                Assert.Empty(calls);
            }
            finally
            {
                form.Close();
            }
        });
    }

    [Fact]
    public void TranslateForm_CheckingAnotherEngine_PopsCardSideBySideAndAutoTranslates()
    {
        RunSta(() =>
        {
            var calls = new List<(TranslateChoice Choice, string Text, string Target)>();
            using var form = NewForm(TranslateChoice.Xfyun, (choice, text, target, _, _) =>
            {
                calls.Add((choice, text, target));
                return Task.FromResult(new TranslateOutcome($"{choice}:{text}", "en"));
            });
            ShowOffscreen(form);
            try
            {
                var entries = Entries(form);
                var checks = entries.Select(e => Entry<CheckBox>(e, "Check")).ToList();
                var input = (RichTextBox)FormField(form, "_input");
                var status = (Label)FormField(form, "_status");
                input.Text = "你好";

                // 勾上微软：立刻弹出第二个结果框并用微软自动译一遍。
                checks[1].Checked = true;
                Assert.Equal([(TranslateChoice.Microsoft, "你好", "auto")], calls);

                var cardMicrosoft = Entry<Control>(entries[1], "Card");
                var cardXfyun = Entry<Control>(entries[2], "Card");
                Assert.True(cardMicrosoft.Visible);
                Assert.True(cardXfyun.Visible);
                Assert.Equal("Microsoft:你好", Entry<RichTextBox>(entries[1], "Box").Text);
                Assert.Equal("英语", Entry<Label>(entries[1], "Meta").Text);
                Assert.True(Entry<RoundedButton>(entries[1], "Copy").Enabled);
                Assert.Equal("", Entry<RichTextBox>(entries[2], "Box").Text);
                Assert.Equal("已译成英语", status.Text);

                // 两个结果框并排等宽，微软在左、讯飞在右（按固定顺序排）。
                Assert.True(cardMicrosoft.Left < cardXfyun.Left);
                Assert.Equal(cardMicrosoft.Right + 8, cardXfyun.Left);
                Assert.Equal(cardMicrosoft.Top, cardXfyun.Top);
                Assert.Equal(cardMicrosoft.Height, cardXfyun.Height);
                Assert.InRange(Math.Abs(cardMicrosoft.Width - cardXfyun.Width), 0, 1);

                // 点「翻译」：勾着的引擎一起译。
                calls.Clear();
                RunTask(Invoke(form, "TranslateAllAsync"));
                Assert.Equal(2, calls.Count);
                Assert.Contains((TranslateChoice.Microsoft, "你好", "auto"), calls);
                Assert.Contains((TranslateChoice.Xfyun, "你好", "auto"), calls);
                Assert.Equal("Microsoft:你好", Entry<RichTextBox>(entries[1], "Box").Text);
                Assert.Equal("Xfyun:你好", Entry<RichTextBox>(entries[2], "Box").Text);
                Assert.Equal("已译成英语", status.Text);

                // 再勾豆包：三个结果框等宽排开；窗口不够宽时自动加宽。
                var initialWidth = form.ClientSize.Width;
                checks[3].Checked = true;
                var needed = 40 + 3 * 220 + 2 * 8;
                var expectedWidth = initialWidth >= needed ? initialWidth : Math.Min(needed, Screen.FromControl(form).WorkingArea.Width);
                Assert.Equal(expectedWidth, form.ClientSize.Width);
                var visibleCards = new[] { 1, 2, 3 }.Select(i => Entry<Control>(entries[i], "Card")).ToList();
                for (var i = 1; i < visibleCards.Count; i++)
                {
                    Assert.True(visibleCards[i - 1].Right < visibleCards[i].Left);
                }

                Assert.InRange(Math.Abs(visibleCards[0].Width - visibleCards[1].Width), 0, 1);
                Assert.InRange(Math.Abs(visibleCards[1].Width - visibleCards[2].Width), 0, 2);
                var host = (Control)FormField(form, "_resultsHost");
                Assert.True(visibleCards[2].Right <= host.ClientSize.Width);

                // 取消勾选：结果框收起并清空，不再参与翻译。
                checks[1].Checked = false;
                Assert.False(cardMicrosoft.Visible);
                Assert.Equal("", Entry<RichTextBox>(entries[1], "Box").Text);
                Assert.False(Entry<RoundedButton>(entries[1], "Copy").Enabled);
                calls.Clear();
                RunTask(Invoke(form, "TranslateAllAsync"));
                Assert.Equal([TranslateChoice.Xfyun, TranslateChoice.Doubao], calls.Select(c => c.Choice).ToArray());
            }
            finally
            {
                form.Close();
            }
        });
    }

    [Fact]
    public void TranslateForm_PerEngineFailureStaysInThatCardAndStatus()
    {
        RunSta(() =>
        {
            using var form = NewForm(TranslateChoice.Xfyun, (choice, text, _, _, _) =>
            {
                if (choice == TranslateChoice.Microsoft)
                {
                    throw new TranslateException("", "还没填微软翻译（Azure）凭据");
                }

                return Task.FromResult(new TranslateOutcome($"好:{text}", "en"));
            });
            ShowOffscreen(form);
            try
            {
                var entries = Entries(form);
                var checks = entries.Select(e => Entry<CheckBox>(e, "Check")).ToList();
                var input = (RichTextBox)FormField(form, "_input");
                var status = (Label)FormField(form, "_status");
                input.Text = "hello";
                checks[1].Checked = true;
                RunTask(Invoke(form, "TranslateAllAsync"));

                var msBox = Entry<RichTextBox>(entries[1], "Box");
                Assert.Equal("还没填微软翻译（Azure）凭据", msBox.Text);
                Assert.Equal(TranslateUi.ErrorColor, msBox.ForeColor);
                Assert.False(Entry<RoundedButton>(entries[1], "Copy").Enabled);
                Assert.Equal("", Entry<Label>(entries[1], "Meta").Text);
                Assert.False(Entry<Label>(entries[1], "Hint").Visible);

                var xfBox = Entry<RichTextBox>(entries[2], "Box");
                Assert.Equal("好:hello", xfBox.Text);
                Assert.Equal(TranslateUi.InkColor, xfBox.ForeColor);
                Assert.Equal("1 个引擎翻译失败", status.Text);
                Assert.Equal(TranslateUi.ErrorColor, status.ForeColor);

                // 取消勾选坏掉的那个，底部状态回到剩下的那个。
                checks[1].Checked = false;
                Assert.Equal("已译成英语", status.Text);

                // 重新勾上：卡片清掉旧错误，再按空输入等正常状态待命。
                input.Text = "";
                checks[1].Checked = true;
                Assert.Equal("", msBox.Text);
                Assert.Equal(TranslateUi.InkColor, msBox.ForeColor);
                Assert.True(Entry<Control>(entries[1], "Card").Visible);
            }
            finally
            {
                form.Close();
            }
        });
    }

    [Fact]
    public void TranslateForm_EmptyInputOrNoEngineChecked_ShowsHintWithoutCallingTranslate()
    {
        RunSta(() =>
        {
            var calls = 0;
            using var form = NewForm(TranslateChoice.Doubao, (_, _, _, _, _) =>
            {
                calls++;
                return Task.FromResult(new TranslateOutcome("x", "en"));
            });
            ShowOffscreen(form);
            try
            {
                var entries = Entries(form);
                var checks = entries.Select(e => Entry<CheckBox>(e, "Check")).ToList();
                var input = (RichTextBox)FormField(form, "_input");
                var status = (Label)FormField(form, "_status");

                // 勾着豆包（没有凭据也不该在空输入时报错）。
                Assert.True(checks[3].Checked);
                RunTask(Invoke(form, "TranslateAllAsync"));
                Assert.Equal("先输入要翻译的文字", status.Text);
                Assert.Equal(0, calls);

                // 有输入但一个引擎都没勾。
                input.Text = "hello";
                checks[3].Checked = false;
                Assert.False(Entry<Control>(entries[3], "Card").Visible);
                Assert.Equal("", status.Text);
                Assert.True(((Label)FormField(form, "_resultsHint")).Visible);
                RunTask(Invoke(form, "TranslateAllAsync"));
                Assert.Equal("至少勾选一个翻译引擎", status.Text);
                Assert.Equal(0, calls);

                // 勾回必应（不需要凭据）就正常译。
                checks[0].Checked = true;
                Assert.Equal(1, calls);
                Assert.Equal("已译成英语", status.Text);
            }
            finally
            {
                form.Close();
            }
        });
    }

    private static TranslateForm NewForm(
        TranslateChoice initialEngine,
        Func<TranslateChoice, string, string, IProgress<string>?, CancellationToken, Task<TranslateOutcome>> translate) =>
        new("auto", initialEngine, translate);

    private static void ShowOffscreen(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-32000, -32000);
        form.Show();
        Application.DoEvents();
    }

    private static object FormField(TranslateForm form, string name) =>
        typeof(TranslateForm).GetField(name, Private)!.GetValue(form)!;

    private static object Invoke(TranslateForm form, string method) =>
        typeof(TranslateForm).GetMethod(method, Private)!.Invoke(form, null)!;

    private static void RunTask(object task) => ((Task)task).GetAwaiter().GetResult();

    private static T Entry<T>(object entry, string property) =>
        (T)entry.GetType().GetProperty(property)!.GetValue(entry)!;

    private static List<object> Entries(TranslateForm form) =>
        ((IEnumerable)FormField(form, "_entries")).Cast<object>().ToList();

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}
