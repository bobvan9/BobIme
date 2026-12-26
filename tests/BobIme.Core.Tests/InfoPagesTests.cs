using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using BobIme.Shell;

namespace BobIme.Core.Tests;

/// <summary>设置页「说明」「关于」只读页，以及设置窗口里的页签顺序。</summary>
public class InfoPagesTests
{
    [Fact]
    public void SettingsForm_HasReadOnlyUsageAndAboutTabs()
    {
        RunSta(() =>
        {
            using var form = new SettingsForm(new AppSettings(), false, null, (_, _) => [], "");
            var tabs = (TabControl)typeof(SettingsForm)
                .GetField("_tabs", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(form)!;
            var titles = tabs.TabPages.Cast<TabPage>().Select(page => page.Text).ToArray();

            Assert.Equal(
                ["常规", "候选", "词序", "按程序定档", "整窗放行", "语音", "说明", "关于"],
                titles);

            // 中英文默认窗口和整窗放行分成两页，各是一张独立的表，页面上各自写明用途。
            var modeGrid = Assert.Single(AllControls(tabs.TabPages[3]).OfType<DataGridView>());
            Assert.Equal(["程序名", "默认档位"],
                modeGrid.Columns.Cast<DataGridViewColumn>().Select(column => column.HeaderText));
            var modeNotes = string.Join("\n", AllControls(tabs.TabPages[3]).OfType<Label>().Select(label => label.Text));
            Assert.Contains("中英文默认窗口", modeNotes);
            Assert.Contains("只管自动切换中英文档位", modeNotes);
            Assert.DoesNotContain("Bob 五笔整个撒手", modeNotes);

            var passGrid = Assert.Single(AllControls(tabs.TabPages[4]).OfType<DataGridView>());
            Assert.Equal(["程序名"],
                passGrid.Columns.Cast<DataGridViewColumn>().Select(column => column.HeaderText));
            var passNotes = string.Join("\n", AllControls(tabs.TabPages[4]).OfType<Label>().Select(label => label.Text));
            Assert.Contains("整窗放行窗口", passNotes);
            Assert.Contains("Bob 五笔整个撒手", passNotes);
            Assert.Contains("和「按程序定档」页的区别", passNotes);

            var usagePage = tabs.TabPages[6];
            var usage = Assert.IsType<RichTextBox>(Assert.Single(usagePage.Controls));
            Assert.True(usage.ReadOnly);
            Assert.Contains("联网范围", usage.Text);
            Assert.Contains("托盘菜单", usage.Text);
            Assert.Contains("窗口分八页", usage.Text);
            Assert.DoesNotContain("翻译", usage.Text);

            var aboutPage = tabs.TabPages[7];
            var about = Assert.IsType<RichTextBox>(Assert.Single(aboutPage.Controls));
            Assert.True(about.ReadOnly);
            Assert.Contains("版本信息", about.Text);
            Assert.Contains("日志目录", about.Text);
            Assert.Contains(InfoPages.OpenLogsLabel, about.Text);
        });
    }

    private static IEnumerable<Control> AllControls(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in AllControls(child))
            {
                yield return descendant;
            }
        }
    }

    [Fact]
    public void About_HasOpenLogsDirectoryLink()
    {
        var row = InfoPages.About()
            .SelectMany(section => section.Rows)
            .Single(candidate => candidate.Key == "日志目录");

        Assert.Equal(Path.GetDirectoryName(AppSettings.FilePath), row.Text);
        Assert.Equal(InfoPages.OpenLogsLabel, row.Link);
    }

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
