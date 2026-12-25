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

            Assert.Equal(["常规", "候选", "词序", "按程序定档", "语音", "说明", "关于"], titles);

            var usagePage = tabs.TabPages[5];
            var usage = Assert.IsType<RichTextBox>(Assert.Single(usagePage.Controls));
            Assert.True(usage.ReadOnly);
            Assert.Contains("联网范围", usage.Text);
            Assert.Contains("托盘菜单", usage.Text);
            Assert.DoesNotContain("翻译", usage.Text);

            var aboutPage = tabs.TabPages[6];
            var about = Assert.IsType<RichTextBox>(Assert.Single(aboutPage.Controls));
            Assert.True(about.ReadOnly);
            Assert.Contains("版本信息", about.Text);
            Assert.Contains("日志目录", about.Text);
            Assert.Contains(InfoPages.OpenLogsLabel, about.Text);
        });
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
