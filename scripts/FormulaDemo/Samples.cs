using System.Windows.Input;
using QuickTranslate.Helpers;
using QuickTranslate.UI;

internal sealed record Scene(string Id, string Name, string Text, string? Thought = null);

internal static class Samples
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
        a_1+a_2+a_3+a_4+a_5+a_6+a_7+a_8+a_9+a_{10}+a_{11}+a_{12}+a_{13}+a_{14}+a_{15}+a_{16}+a_{17}+a_{18}+a_{19}+a_{20}+a_{21}+a_{22}
        $$

        ### 6. 矩阵与分段函数
        \[\begin{pmatrix}a&b\\c&d\end{pmatrix}\qquad f(x)=\begin{cases}x^2&x\ge0\\-x&x<0\end{cases}\]

        按 Esc 关闭演示。
        """;

    private const string Plain = """
        一场小雨过后，湖面恢复了平静。沿湖的小路被水洗得发亮，风从树梢穿过。

        At dusk the sky cleared. 中文与 English、数字 2026、标点和括号（示例）混排。

        双击试试数据库、阅读体验、don't、in**ter**face 和 `get_user_name`。

        三击这段文字的任意一行，检查是否选中了整个段落。也可以从这里开始拖动，跨过空行选择下一段。

        这是最后一段。试试双击选词、跨段复制和缩放窗口。
        """;

    private const string Lists = """
        # 城市观察笔记

        ## 一、准备工作

        - **记录**时间和天气
        - 整理素材
          - 照片
          - *现场笔记*

        ### 二、回顾

        1. 选取三个不同时间点。
        2. 比较水面上的光线变化。

        > 同一个地点，在不同的光线下会呈现不同的颜色。
        """;

    private const string Code = """
        ## 代码与转义

        行内代码 `$x$` 和下面的字符串应保留原样。

        ```csharp
        static double Area(double radius)
        {
            // 这里的 $x$ 不是数学公式
            return Math.PI * radius * radius;
        }
        ```

        ```python
        user_name = "reader"
        print("A long line for testing narrow windows, text wrapping, selection and copying without losing characters.")
        ```
        """;

    private const string Table = """
        ## 观测记录

        | 日期 | 地点 | 温度 | 天气 | 备注 |
        | --- | --- | ---: | --- | --- |
        | 周一 | 湖边 | 20°C | 晴 | 湿度 65.5% |
        | 周二 | 山顶 | 13°C | 阴 | 一段可自动换行的长备注，用于检查窄窗口下的列宽 |
        | 周三 | 河谷 | 16°C | 雨 | sample_2026_0123456789 |
        """;

    private const string Broken = """
        ## 异常与降级

        价格 $20，转义 \$5，行内代码 `$x$`。

        $$\unknownDemoCommand{x}$$

        正常公式 $a^2+b^2=c^2$ 仍可独立显示。

        未闭合的公式 \[\frac{1}{2}
        """;

    private const string Stream = """
        ## 分片输出

        从行内公式 $x=\frac{-b\pm\sqrt{b^2-4ac}}{2a}$ 开始。

        $$
        \begin{aligned}
        a &= 1 + 2 \\
        b &= 3 + 4
        \end{aligned}
        $$

        ```python
        for i in range(3):
            print(i)
        ```

        最后一行保留 **粗体** 和公式 $x=1$。
        """;

    private const string Integrity = """
        ## 接口与版本说明

        GET /api/{id}/users/{userId}

        区间 2025~2026、版本 v1.0~v1.2。模板 {name} 与 {key: value}。

        普通文本 x^2 + y^2，行内代码 `x^2 + y^2`，公式 $x^2 + y^2$。

        ~~禁止发布~~ 与 **允许发布**，a &lt; b &amp;&amp; c &gt; d

        - [x] 审核
        - [ ] 发布

        5. 执行
        6. 检查

        ![状态图](https://example.org/chart.png) · 参考[^3]

        [^3]: 示例仅显示图片说明，未下载图片。
        """;

    private const string Selection = """
        前文

        | 项 | 值 |
        | :--- | ---: |
        | FOO | $x$ |
        | BAR | 2 |

        ```python
        print(123)
        ```

        后文

        | 名称 | 示例 | 说明 |
        | --- | :---: | ---: |
        | 分式 | $\frac{1}{2}$ | 甲<br>乙 |
        | 矩阵 | $\begin{pmatrix}a&b\\c&d\end{pmatrix}$ | $|x|$ |
        | 代码 | `a|b` | a\|b |
        """;

    internal static string Grid(int columns, int rows)
    {
        string Row(Func<int, string> value) =>
            "| " + string.Join(" | ", Enumerable.Range(1, columns).Select(value)) + " |\n";
        return Row(i => $"指标{i:D2}") + Row(i => i % 2 == 0 ? "---:" : ":---:") +
            string.Concat(Enumerable.Range(1, rows).Select(r => Row(i => $"{r * 100 + i}.75%")));
    }

    private static string Nested() => string.Join("\n", Enumerable.Range(0, 13)
        .Select(i => new string(' ', i * 2) + $"- 层级{i} 内容 abcdefghi")) + "\n\n" + """
        > 引用
        >
        > > 第二层引用 [!NOTE] ==保留标记==

        ```math
        \frac{a}{b}
        ```

        ```latex
        \begin{document}
        ```

        ```mermaid
        graph TD
         A-->B
        ```
        """ + "\n\nhttps://example.org/" + new string('a', 110);

    private static string Paragraphs(int count) => string.Join("\n\n",
        Enumerable.Range(1, count).Select(i => $"第 {i:D2} 段　沿着湖岸向北走，记录光线、水面与树影的变化。Scroll and select."));

    public static readonly Scene[] Scenes =
    [
        new("math", "数学公式", Sample),
        new("text", "普通文本", Plain),
        new("lists", "标题列表", Lists),
        new("code", "代码块", Code),
        new("table", "表格", Table),
        new("thought", "长思考链", Paragraphs(26), Paragraphs(18)),
        new("short", "短思考链", Paragraphs(26), "简短的模拟内容，展开后应能直接滚动正文。"),
        new("mixed", "混合内容", string.Join("\n\n", Lists, Sample, Table, Code, Plain), Paragraphs(12)),
        new("stream", "流式输出", Stream),
        new("broken", "异常内容", Broken),
        new("integrity", "内容保真", Integrity),
        new("selection", "混排取词", Selection),
        new("wide", "宽表", "## 基准测试 · 24 列\n\n" + Grid(24, 2) + "\n表格结束。"),
        new("large", "长表", "前言\n\n" + Grid(8, 255) + "\n结束"),
        new("nested", "深层排版", Nested()),
        new("long", "长内容", Paragraphs(180))
    ];

    public static LogViewerWindow LogPreview()
    {
        var timestamp = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        var levels = Enum.GetValues<LogLevel>();
        var rows = Enumerable.Range(0, 500).Select(i =>
        {
            var context = new Dictionary<string, object?> { ["duration_ms"] = i * 17 % 1000 };
            if (i % 7 == 0)
                context["stage"] = string.Join(".", Enumerable.Repeat("sample", 20));
            return new LogEntry(timestamp.AddSeconds(i), levels[i % levels.Length],
                i % 2 == 0 ? "Preview" : "Worker", $"demo.event_{i:D3}", context, string.Empty);
        }).ToArray();
        var logs = new LogViewerWindow(new(), new(), new Dictionary<string, IReadOnlyList<LogEntry>>
        {
            ["混合级别 · 500 条"] = rows,
            ["少量数据 · 5 条"] = rows[..5],
            ["空列表"] = []
        });
        logs.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                logs.Close();
        };
        return logs;
    }
}
