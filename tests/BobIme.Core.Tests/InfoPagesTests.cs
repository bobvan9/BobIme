using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using BobIme.Shell;
using BobIme.Shell.Translate;

namespace BobIme.Core.Tests;

/// <summary>设置「帮助」页：内嵌的翻译引擎凭据申请教程、受限 Markdown 排版与链接，以及设置窗口里的页签顺序。</summary>
public class InfoPagesTests
{
    [Fact]
    public void HelpDocument_EmbeddedTutorial_CoversXfyunStepsAndOtherEngines()
    {
        var doc = InfoPages.HelpDocument();

        Assert.Contains("翻译引擎凭据申请教程", doc);

        // 讯飞：三项凭据、申请入口、两项同名服务的区分、免费包与常见报错。
        Assert.Contains("讯飞机器翻译（新）", doc);
        Assert.Contains("讯飞 APPID", doc);
        Assert.Contains("讯飞 APIKey", doc);
        Assert.Contains("讯飞 APISecret", doc);
        Assert.Contains("https://console.xfyun.cn/app/myapp", doc);
        Assert.Contains("https://www.xfyun.cn/services/xftrans", doc);
        Assert.Contains("itrans.xf-yun.com/v1/its", doc);
        Assert.Contains("itrans.xfyun.cn/v2/its", doc);
        Assert.Contains("服务接口认证信息", doc);
        Assert.Contains("11200", doc);
        Assert.Contains("200 万字符", doc);

        // 其余引擎与凭据文件位置。
        // 微软：先注册订阅并验证支付方式，搜「翻译工具」建单服务资源，F0 每个订阅只能建一个，到「密钥和终结点」拿密钥 1 和英文区域名。
        Assert.Contains("微软翻译（Azure）", doc);
        Assert.Contains("https://portal.azure.com", doc);
        Assert.Contains("验证支付方式", doc);
        Assert.Contains("「翻译工具」", doc);
        Assert.Contains("不要选多服务", doc);
        Assert.Contains("每个订阅只能建一个 F0", doc);
        Assert.Contains("密钥和终结点", doc);
        Assert.Contains("密钥 1", doc);
        Assert.Contains("位置/区域", doc);
        Assert.Contains("eastasia", doc);
        Assert.Contains("southeastasia", doc);
        Assert.Contains("不要填终结点 URL", doc);
        Assert.Contains("豆包（火山方舟）", doc);
        Assert.Contains(TranslateProtocol.VisionModel, doc);
        Assert.Contains(TranslateProtocol.TextModel, doc);
        Assert.Contains("https://console.volcengine.com/ark", doc);
        Assert.Contains("必应网页翻译（免 Key）", doc);
        Assert.Contains("translate-xfyun.txt", doc);
        Assert.Contains("translate-ms.txt", doc);
        Assert.Contains("translate-key.txt", doc);
    }

    [Fact]
    public void FillHelp_RendersHeadingsListsAndClickableLinks()
    {
        RunSta(() =>
        {
            using var body = new Font("Microsoft YaHei UI", 9.75f);
            using var bold = new Font("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
            using var box = InfoPages.NewBox(body);
            box.Size = new Size(900, 600);
            var clicked = new List<string>();
            const string markdown =
                "# 总标题\n\n## 小标题\n\n引导段落。\n\n### 步骤\n\n1. 打开 https://www.xfyun.cn ，注册。\n2. 第二步。\n\n- 项目一（https://example.com/a?b=1）。\n- 项目二。\n";

            InfoPages.FillHelp(box, markdown, body, bold, clicked.Add);

            var text = box.Text;
            Assert.DoesNotContain("#", text);
            Assert.Contains("总标题\n\n小标题", text);
            Assert.Contains("•\t项目一（https://example.com/a?b=1）。", text);
            Assert.Contains("1.\t打开 https://www.xfyun.cn ，注册。", text);
            Assert.Contains("2.\t第二步。", text);

            ClickChar(box, text.IndexOf("https://www.xfyun.cn", StringComparison.Ordinal));
            Assert.Equal(["https://www.xfyun.cn"], clicked);

            ClickChar(box, text.IndexOf("https://example.com/a?b=1", StringComparison.Ordinal));
            Assert.Equal(["https://www.xfyun.cn", "https://example.com/a?b=1"], clicked);

            // 点普通文字不给链接回调。
            ClickChar(box, text.IndexOf("项目二", StringComparison.Ordinal));
            Assert.Equal(2, clicked.Count);
        });
    }

    [Fact]
    public void SettingsForm_HasReadOnlyHelpTabBetweenTranslateAndUsage()
    {
        RunSta(() =>
        {
            using var form = new SettingsForm(new AppSettings(), false, null, (_, _) => [], "", "");
            var tabs = (TabControl)typeof(SettingsForm)
                .GetField("_tabs", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(form)!;
            var titles = tabs.TabPages.Cast<TabPage>().Select(page => page.Text).ToArray();

            Assert.Equal(["常规", "候选", "词序", "按程序定档", "语音", "翻译", "帮助", "说明", "关于"], titles);

            var helpPage = tabs.TabPages[6];
            var box = Assert.IsType<RichTextBox>(Assert.Single(helpPage.Controls));
            Assert.True(box.ReadOnly);
            Assert.Contains("讯飞机器翻译（新）", box.Text);
            Assert.Contains("https://www.xfyun.cn/services/xftrans", box.Text);
            Assert.Contains("•\t", box.Text);
        });
    }

    private static void ClickChar(RichTextBox box, int charIndex)
    {
        Assert.True(charIndex >= 0);
        var point = box.GetPositionFromCharIndex(charIndex);
        point.Offset(1, 4);
        var onClick = typeof(Control).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        onClick.Invoke(box, [new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0)]);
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
