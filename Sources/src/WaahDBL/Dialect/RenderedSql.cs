using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 一次渲染的完整产物：SQL 文本 + 参数清单（+ 投影绑定表）。
    /// <para>
    /// <c>ToRendered()</c> 是文本出口，Golden 测试对 <see cref="Sql"/> 逐字符断言，
    /// 执行层对 <see cref="Parameters"/> 逐条建参——两处消费同一份产物，不可能漂移。
    /// </para>
    /// <para>
    /// ★ <b><c>ToRendered()</c> 是含绑定表产物的唯一主入口</b>（P29 契约）：只看 SQL 用
    /// <c>ToRendered()</c>，需要「列 → 属性」信息（自写物化 / 缓存 / 诊断）必须走
    /// <c>ToRendered()</c>。完整契约见
    /// <c>MyOrmDocs/02-Proposals/MyOrm-V34-Whole-Entity-Projection-MultiLevel.md</c> §5。
    /// </para>
    /// </summary>
    public sealed class RenderedSql
    {
        /// <summary>SQL 文本（参数已占位化，不含任何值）。</summary>
        public string Sql { get; private set; }

        /// <summary>按出现顺序排列的参数清单。</summary>
        public IReadOnlyList<ParameterSpec> Parameters { get; private set; }

        /// <summary>
        /// 是否发生了能力降级（V70，当前唯一来源：Upsert 的「跳过无变化」在 MySQL 上被降级）。
        /// <para>
        /// 默认 false；<c>UpsertBuilder</c> 在守卫裁决「降级」后置 true，供 <c>Execute</c> 回填
        /// <c>UpsertResult.WasFallback</c>。普通 SELECT / INSERT / UPDATE / DELETE 恒为 false。
        /// </para>
        /// <para>
        /// ★ <b>setter 是 private 的</b>（P44）：外部只能通过 <see cref="AsFallback"/> 拿一份
        /// 带标记的副本。这样「<c>new RenderedSql(x.Sql, x.Parameters) { FallbackOccurred = true }</c>」
        /// 这种<b>逐个抄字段</b>的写法<b>写不出来</b> —— 它已经漏过一次
        /// （<c>ExplicitPhysicalNames</c> 丢了 ⇒ 会话丢失后 Upsert 的降级分支被守卫误杀）。
        /// 把错误的写法从"靠人记住"变成"编译不过"。
        /// </para>
        /// </summary>
        public bool FallbackOccurred { get; private set; }

        /// <summary>
        /// 本语句<b>显式声明</b>的物理表名（<c>db.Table("t")</c> / 分表覆盖），null = 没有。
        /// <para>
        /// <b>唯一用途</b>：临时表会话丢失后，「失效临时表名」的守卫会拒掉所有提到那个名字的语句
        /// （防静默落回同名业务表）。而 <c>db.Table("t")</c> 是用户<b>显式表态</b>"我要物理表 t" ——
        /// 那句 SQL 里的 <c>t</c> 不是那张（已经随会话消失的）临时表，所以它是唯一例外。
        /// </para>
        /// <para>
        /// 由 <c>StatementCompiler.Compile</c> 填充：只在本 Context <b>确实有失效名</b>时才遍历节点
        /// （见 <c>WaahDBLContext.AttachExplicitPhysicalNames</c>）—— 正常路径零成本、不分配。
        /// </para>
        /// </summary>
        internal IList<string> ExplicitPhysicalNames { get; set; }

        /// <summary>
        /// 投影绑定表（P28 整体实体投影 / P29 多层）：把 SELECT 输出列与结果对象的属性槽位对应起来。
        /// <para>
        /// 只在<b>投影链</b>（<c>Select</c> 之后）且<b>确有绑定必要时</b>填充 —— 即投影里含
        /// 整实体展开或嵌套对象；纯逐列投影与 DML 查询恒为空列表（物化走老的「属性序 ↔ 列序」）。
        /// </para>
        /// <para>
        /// 消费要点：① 元素 = 结果对象的<b>成员序</b>；② 标量节点用
        /// <see cref="ProjectionBinding.ColumnIndex"/> 按<b>序号</b>读列（不要按列名，
        /// 方言会折叠大小写）；③ 容器节点（<see cref="ProjectionBinding.Children"/>）递归按
        /// <see cref="ProjectionBinding.Ctor"/> 造对象；④ <b>一列可被多个绑定引用</b>（去重），
        /// 「列 → 属性」反查必须取全部命中。
        /// </para>
        /// </summary>
        public List<ProjectionBinding> ProjectionBindings { get; private set; }

        /// <summary>
        /// 构造渲染产物。
        /// </summary>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数清单。</param>
        public RenderedSql(string sql, IReadOnlyList<ParameterSpec> parameters)
        {
            Sql = sql;
            Parameters = parameters;
            ProjectionBindings = new List<ProjectionBinding>();
        }

        /// <summary>
        /// 生成「<b>同一份产物、只把降级标记置上</b>」的副本（P44）。
        /// <para>
        /// <b>为什么不能写成 <c>new RenderedSql(rendered.Sql, rendered.Parameters) { FallbackOccurred = true }</c></b>：
        /// 那种写法只抄了两个字段，<see cref="ExplicitPhysicalNames"/> 与
        /// <see cref="ProjectionBindings"/> 全丢。前者的后果不是报错而是<b>误杀</b> ——
        /// 会话丢失后，走「跳过无变化被降级」这条路的 Upsert 即使目标是 <c>db.Table("x")</c>，
        /// 也会被「失效临时表名」守卫拦下（同一条语句走查询路径不拦）。凡是"逐个 new 字段"的复制
        /// 都会随字段增加而漏，所以收成一处：**新增字段时只改这里**。
        /// </para>
        /// </summary>
        /// <returns>降级标记为 true 的产物副本。</returns>
        internal RenderedSql AsFallback()
        {
            RenderedSql copy = new RenderedSql(Sql, Parameters);
            copy.FallbackOccurred = true;
            copy.ExplicitPhysicalNames = ExplicitPhysicalNames;
            copy.ProjectionBindings = ProjectionBindings;
            return copy;
        }

        /// <summary>
        /// 返回 SQL 文本。
        /// </summary>
        /// <returns>SQL 文本。</returns>
        public override string ToString()
        {
            return Sql;
        }

        /// <summary>
        /// 生成一份<b>可直接粘贴到数据库执行</b>的 SQL：把每个参数占位符替换成它的<b>值字面量</b>。
        /// <para>
        /// <b>动机</b>：<see cref="Sql"/> 里是 <c>@p0</c> / <c>:p0</c> 这类占位符，复制到 SQL 客户端
        /// （SSMS / DataGrip / psql …）里直接跑会因「变量未定义」报错。本方法把值内联进去，
        /// 得到一句「参数已实参化」的完整 SQL，人拿到就能执行、对照结果，无需手工填参。
        /// </para>
        /// <para>
        /// <b>为什么内联值、而不是 <c>DECLARE @p0 int = …</c></b>：<c>DECLARE</c> 变量声明是
        /// T-SQL 专属语法（MySQL 是 <c>SET @x</c>，PostgreSQL / Oracle / SQLite 根本没有标准 SQL
        /// 变量声明、要靠客户端元命令）。值内联是<b>五库通吃</b>的唯一形态——int 不加引号、
        /// 字符串加引号转义、null 写成 <c>NULL</c>、bool 写成 <c>1/0</c>，任何方言都能原样执行。
        /// </para>
        /// <para>
        /// <b>铁律不受影响</b>：本方法不改动 <see cref="Sql"/>，只生成一份<b>仅供人工调试</b>的派生文本。
        /// ORM 执行仍走参数化（<see cref="Parameters"/> 绑定），内联只发生在「给人看的这份副本」里。
        /// </para>
        /// <para>
        /// <b>已知边界</b>：若某字符串参数的值里恰好含另一个参数名（如 <c>@p1</c> 的值是 <c>"见 @p2"</c>），
        /// 替换会误伤字面量内部的文本。这是调试辅助的固有取舍，概率极低、且不影响生产执行。
        /// </para>
        /// </summary>
        /// <returns>参数已内联为字面量的完整 SQL。</returns>
        public string ToExecutableSql()
        {
            if (Parameters == null || Parameters.Count == 0)
            {
                return Sql;
            }

            // 按参数名长度降序：先匹配 @p10 再 @p1，避免 @p1 误吞 @p10 的前缀。
            List<ParameterSpec> ordered = new List<ParameterSpec>(Parameters);
            ordered.Sort(delegate(ParameterSpec a, ParameterSpec b)
            {
                return b.Name.Length - a.Name.Length;
            });

            StringBuilder sb = new StringBuilder(Sql.Length + 32);
            int i = 0;
            while (i < Sql.Length)
            {
                bool matched = false;

                // 只在当前位置是参数名前缀字符时尝试匹配（@ 或 :）。
                char head = Sql[i];
                if (head == '@' || head == ':')
                {
                    for (int k = 0; k < ordered.Count; k++)
                    {
                        ParameterSpec p = ordered[k];
                        if (i + p.Name.Length <= Sql.Length
                            && string.CompareOrdinal(Sql, i, p.Name, 0, p.Name.Length) == 0)
                        {
                            sb.Append(RenderLiteral(p));
                            i += p.Name.Length;
                            matched = true;
                            break;
                        }
                    }
                }

                if (!matched)
                {
                    sb.Append(head);
                    i++;
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 把一个参数值写成 SQL 字面量（按<b>运行时类型</b>，而非 <see cref="ParameterSpec.DbType"/>，
        /// 因为后者常为 null，且 Oracle 的 bool→short 归一化后 <see cref="ParameterSpec.Value"/> 已是 short）。
        /// </summary>
        private static string RenderLiteral(ParameterSpec parameter)
        {
            object value = parameter.Value;
            if (value == null || value == DBNull.Value)
            {
                return "NULL";
            }

            Type type = value.GetType();

            // 布尔：跨库统一 1/0（SQL Server / PG / MySQL / SQLite / Oracle 都认）。
            if (type == typeof(bool))
            {
                return (bool)value ? "1" : "0";
            }

            // 整数族：原样（不变文化）。
            if (type == typeof(int) || type == typeof(long) || type == typeof(short)
                || type == typeof(byte) || type == typeof(uint) || type == typeof(ulong)
                || type == typeof(ushort) || type == typeof(sbyte))
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            // 小数 / 浮点：不变文化（小数点恒为 .）。
            if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            // 字符串 / 字符：加单引号，内部单引号翻倍。
            if (type == typeof(string))
            {
                return Quote((string)value);
            }
            if (type == typeof(char))
            {
                return Quote(value.ToString());
            }

            // 日期时间族。
            if (type == typeof(DateTime))
            {
                return Quote(((DateTime)value).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
            }
            if (type == typeof(DateTimeOffset))
            {
                return Quote(((DateTimeOffset)value).ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
            }
            if (type == typeof(TimeSpan))
            {
                return Quote(((TimeSpan)value).ToString("c", CultureInfo.InvariantCulture));
            }

            // Guid：加引号（各库都能从字符串解析）。
            if (type == typeof(Guid))
            {
                return Quote(value.ToString());
            }

            // 二进制：SQL 标准的 X'…' 十六进制字面量。
            if (type == typeof(byte[]))
            {
                return "X'" + BitConverter.ToString((byte[])value).Replace("-", "") + "'";
            }

            // 枚举：按其底层数值。
            if (type.IsEnum)
            {
                return Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            }

            // 兜底：转字符串 + 引号。
            return Quote(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        /// <summary>把字符串写成带引号、单引号已转义的 SQL 字面量。</summary>
        private static string Quote(string text)
        {
            if (text == null)
            {
                return "NULL";
            }
            return "'" + text.Replace("'", "''") + "'";
        }
    }
}
