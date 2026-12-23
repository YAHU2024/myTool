using System.IO;
using System.Windows;
using QuickTranslate.Core;
using QuickTranslate.Helpers;
using QuickTranslate.Models;
using QuickTranslate.UI;

internal static class Program
{
    private const string Sample = """
        ## 公式排版示例

        根据质能方程 $E=mc^2$，能量与质量成正比。行内分式 \(\frac{a}{b}\) 也可以直接阅读。

        ### 1. 微分方程
        $$
        \frac{d^2y}{dx^2} + 3\frac{dy}{dx} + 2y = \sin(x)
        $$

        ### 2. 多重积分
        $$
        \int_{0}^{1}\int_{0}^{1}\int_{0}^{1} e^{-(x^2+y^2+z^2)}\,dx\,dy\,dz
        $$

        ### 3. 拉格朗日乘数法
        $$
        L(x,y,\lambda) = f(x,y) - \lambda (g(x,y) - c)
        $$

        ### 4. 傅里叶变换
        $$
        \mathcal{F}\{f(x)\} = \int_{-\infty}^{\infty} f(x)e^{-2\pi i x \xi}\,dx
        $$

        ### 5. 超宽公式
        $$
        a_1+a_2+a_3+a_4+a_5+a_6+a_7+a_8+a_9+a_{10}+a_{11}+a_{12}+a_{13}+a_{14}
        $$

        ### 6. 矩阵与分段函数
        \[\begin{pmatrix}a&b\\c&d\end{pmatrix}\qquad f(x)=\begin{cases}x^2&x\ge0\\-x&x<0\end{cases}\]

        按 Esc 关闭演示。
        """;

    [STAThread]
    private static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        using var renderer = MathFormulaRenderer.Initialize(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuickTranslate", "MathWebView2-Demo"));
        var window = new FloatingWindow
        {
            Title = "QuickTranslate 公式演示",
            ShowActivated = true,
            ShowInTaskbar = true,
            Topmost = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.SuspendAutoHide();
        window.BeginReplacement();
        window.SetSessionView(Guid.NewGuid(), ContentType.Translation,
            new ModeResultState(ModeResultStatus.Completed, Sample, null, 1, 0, false));
        // BeginReplacement hides the window until the presenter finishes layout.
        window.Opacity = 1;
        window.IsHitTestVisible = true;
        window.HideRequested += () => window.Dispatcher.InvokeAsync(window.Close);
        window.ContentRendered += (_, _) => window.Activate();
        app.Run(window);
    }
}
