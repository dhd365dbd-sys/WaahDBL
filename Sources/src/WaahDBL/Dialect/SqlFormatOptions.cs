using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// SQL 美化输出配置（pretty print）。
    /// <para>
    /// <b>与方言无关</b>：美化只改"长什么样"，不改"是什么"。
    /// 五库的美化规则完全一致，因此本类<b>不挂 <see cref="IDialect"/></b>，
    /// 而是随 <c>WaahDBLOptions.Format</c> → <c>WaahDBLContext</c> → provider 的渲染器一路传入。
    /// </para>
    /// <para>
    /// <b>默认关闭</b>：<see cref="Enabled"/> = false 时渲染器逐字节等价于历史单行输出，
    /// 保证既有约 200 处"整条 SQL 逐字符断言"的测试与线上日志不受影响。
    /// </para>
    /// <para>
    /// <b>两个开关相互独立</b>：
    /// <see cref="Enabled"/> 管"要不要换行/缩进/对齐"（排版）；
    /// <see cref="ReadableParentheses"/> 管"括号要不要按人的阅读直觉排布"（语义等价，只改括号形态）。
    /// 可以只调括号不排版，也可以只排版不调括号。
    /// </para>
    /// </summary>
    public sealed class SqlFormatOptions
    {
        /// <summary>
        /// 美化总开关（默认 <c>false</c>）。
        /// <para>
        /// <c>false</c>：输出与历史版本逐字节一致的单行 SQL。
        /// <c>true</c>：按本类其余配置输出多行、缩进、列对齐的 SQL。
        /// </para>
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// 是否按<b>人的阅读直觉</b>排布逻辑括号（默认 <c>true</c>）。
        /// <para>
        /// <b>双向微调</b>，且严格保持语义等价（只动括号，不动运算顺序）：
        /// ① <b>该显则显</b> —— OR 的某一侧顶层是 AND 组合时给它加括号，输出
        /// <c>(a AND b) OR (c AND d)</c>，避免人眼把 OR/AND 的优先级看错；
        /// ② <b>该省则省</b> —— <c>NOT</c> 的算子是单条件比较时去掉括号，输出
        /// <c>NOT col &gt; @p0</c> 而不是 <c>NOT (col &gt; @p0)</c>
        /// （NOT 的优先级低于比较运算符，五库一致）。
        /// </para>
        /// <para>
        /// 置 <c>false</c> 得到<b>机械形态</b>：括号完全由运算符优先级推导，不做直觉微调
        /// （<c>a AND b OR c AND d</c>、<c>NOT (col &gt; @p0)</c>）。
        /// </para>
        /// <para>
        /// ★ <b>只对排版出口生效</b>：单行出口（<c>ToRendered()</c>）恒传 <c>null</c> 配置，
        /// 本开关<b>读不到</b> ⇒ 单行输出恒定机械形态。两条出口的语义等价由真库测试锁定
        /// （<c>SqliteSmokeTests.V45_美化不改语义_…</c>）。
        /// </para>
        /// </summary>
        public bool ReadableParentheses { get; set; } = true;

        /// <summary>
        /// 单行最大显示宽度（默认 <c>140</c>）。
        /// <para>
        /// 语义是"一行最多放多宽"，超过就把下一个子句/列换到新行。
        /// 所有换行决策都以本值为准（包括 SELECT 列表、FROM、JOIN…ON、WHERE、
        /// GROUP BY、HAVING、ORDER BY、分页、以及 UNION 等集合运算）。
        /// </para>
        /// <para>
        /// 宽度口径是<b>显示宽度</b>而非字符数：中文/全角字符算 2（详见 <c>PrettyLayout.MeasureWidth</c>）。
        /// 有效下界为 40，设成更小的值会被夹到 40，避免"每个子句都换行"反而更难读。
        /// </para>
        /// </summary>
        public int MaxLineWidth { get; set; } = 140;

        /// <summary>
        /// 缩进风格（默认 <see cref="IndentStyle.Spaces"/>）。</summary>
        public IndentStyle IndentStyle { get; set; } = IndentStyle.Spaces;

        /// <summary>
        /// <see cref="IndentStyle.Spaces"/> 时每级缩进的空格数（默认 <c>4</c>）。</summary>
        public int IndentSize { get; set; } = 4;

        /// <summary>
        /// 缩进（对齐）风格（默认 <see cref="Indentation.Standard"/>）。
        /// <para>
        /// <see cref="Indentation.Standard"/>：关键字独占一行、内容缩进到下一行；
        /// <see cref="Indentation.TabularLeft"/> / <see cref="Indentation.TabularRight"/>：
        /// 关键字不独占行，同层级关键字竖直对齐（左/右），内容紧跟并对齐到统一内容列。
        /// </para>
        /// </summary>
        public Indentation Indentation { get; set; } = Indentation.Standard;

        /// <summary>
        /// 关键字大小写（默认 <see cref="KeywordCase.Preserve"/>，保持原样）。
        /// <para>复合关键字（<c>INNER JOIN</c> / <c>ORDER BY</c> / <c>INSERT INTO</c> 等）
        /// 视为原子 token，绝不拆分。</para>
        /// </summary>
        public KeywordCase KeywordCase { get; set; } = KeywordCase.Preserve;

        /// <summary>
        /// 函数名大小写（默认 <see cref="FunctionCase.Preserve"/>，保持原样）。
        /// <para>识别规则：标识符紧跟 <c>(</c>，且不在关键字/数据类型白名单里。</para>
        /// </summary>
        public FunctionCase FunctionCase { get; set; } = FunctionCase.Preserve;

        /// <summary>
        /// 数据类型名大小写（默认 <see cref="DataTypeCase.Preserve"/>，保持原样）。
        /// <para>仅作用于 CAST/CONVERT 的目标类型与 DDL 列定义里的类型
        /// （如 <c>CAST(x AS DATETIME)</c>、<c>VARCHAR(50)</c>），
        /// 以避免与函数/关键字/列名的歧义。</para>
        /// </summary>
        public DataTypeCase DataTypeCase { get; set; } = DataTypeCase.Preserve;

        /// <summary>
        /// 复制一份（用于在某次查询上局部覆写配置而不影响 Context 级设置）。
        /// </summary>
        public SqlFormatOptions Clone()
        {
            SqlFormatOptions copy = new SqlFormatOptions();
            copy.Enabled = this.Enabled;
            copy.ReadableParentheses = this.ReadableParentheses;
            copy.MaxLineWidth = this.MaxLineWidth;
            copy.IndentStyle = this.IndentStyle;
            copy.IndentSize = this.IndentSize;
            copy.Indentation = this.Indentation;
            copy.KeywordCase = this.KeywordCase;
            copy.FunctionCase = this.FunctionCase;
            copy.DataTypeCase = this.DataTypeCase;
            return copy;
        }

        /// <summary>
        /// 归一化取值（夹住非法数值），渲染前调用一次。
        /// <para>
        /// 对外公开：各 provider 的渲染器在渲染前同样要拿归一化后的配置。
        /// 本方法只做取值夹紧，不含任何方言知识、不改语义。
        /// </para>
        /// </summary>
        public SqlFormatOptions Normalized()
        {
            SqlFormatOptions copy = this.Clone();
            if (copy.MaxLineWidth < 40)
            {
                copy.MaxLineWidth = 40;
            }

            if (copy.IndentSize < 1)
            {
                copy.IndentSize = 1;
            }

            if (copy.IndentSize > 16)
            {
                copy.IndentSize = 16;
            }

            return copy;
        }
    }
}
