using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 参数收集器。**一次查询链共用一份实例**——参数编号必须跨多次
    /// <c>.Where()</c> 调用连续递增，否则第二个 Where 会重新产出 p0 与前者撞名。
    /// </summary>
    internal sealed class ParameterCollector
    {
        private readonly List<ParamNode> _nodes;

        // P80：Sql.Raw 的参数名由载体（Sql.Param）给出，不再按实参顺序硬编码 rawN ⇒ 无需独立计数器。

        internal ParameterCollector()
        {
            _nodes = new List<ParamNode>();
        }

        /// <summary>已收集的参数个数（同时是下一个参数的序号）。</summary>
        internal int Count
        {
            get { return _nodes.Count; }
        }

        /// <summary>
        /// 追加一个参数。编号按加入顺序生成。
        /// </summary>
        /// <param name="value">参数值。</param>
        /// <param name="column">该值所属的列（可为 null，如闭包变量）。用于推导声明类型。</param>
        /// <param name="declaredClrType">
        /// 表达式自身的静态类型（D214）。<b>空值时它是唯一线索</b> ——
        /// 常量既没有列元数据、也没有运行时值，若不带上它，<c>null</c> 参数就只能以「无类型」
        /// 出库；PG 会因此拒绝执行（<c>42P08 无法确定参数类型</c>，真库实测）。
        /// 非空值时值类型优先，这里只做补充。
        /// </param>
        /// <returns>新建的参数节点。</returns>
        internal ParamNode Add(object value, ColumnInfo column, Type declaredClrType = null)
        {
            string name = "p" + _nodes.Count.ToString(CultureInfo.InvariantCulture);

            // ★ 写路径的值转换（D289）：属性上声明了 [ValueConverter] 就先转。
            //   放在这里而不是 ParameterBinder 里，因为**只有这里拿得到 ColumnInfo**
            //   （也就拿得到 Property → 特性）。ParameterBinder 只看得到 ClrType/DbType/Value。
            // ★ 写路径的值转换（D289）：只调 ColumnInfo 一个地方，转换 + 归一都在里面。
            //   有转换器时，声明给驱动的类型必须是 ProviderType（不是 ClrType）——
            //   否则 ParameterBinder 会按属性类型对转换后的值做强转（decimal 属性 → int 值 → 炸）。
            if (column != null && column.Converter != null)
            {
                value = column.ToProviderValue(value);
                declaredClrType = column.ProviderType;
            }

            ParamNode node = Build(name, value, column, declaredClrType);
            _nodes.Add(node);
            return node;
        }

        /// <summary>
        /// 把 <c>Sql.Raw</c> 片段里的一个参数载体转成参数节点（P80）。
        /// <para>
        /// <b>名字来自载体</b>（不再按实参顺序硬编码 <c>rawN</c>）—— 参数名风格由程序员决定，
        /// 也因此天然支持「一个名字在片段里被引用多次」（载体登记一条、片段引用 N 次）。
        /// </para>
        /// <para>
        /// raw 参数<b>不进 <c>_nodes</c></b>：它们随 <c>RawNode.Parameters</c> 进 AST，
        /// 不参与常规参数的自增计数 —— 两个命名空间的隔离由
        /// <c>SqlExpressionTranslator.BuildRaw</c> 的守卫负责，不靠编号规避。
        /// </para>
        /// <para>
        /// 类型声明的优先级：<b>用户的显式声明 &gt; 白名单推导</b>。
        /// 显式声明用来补 <c>TypeRegistry</c> 的盲区（<c>DateTimeOffset</c> / <c>TimeSpan</c> / <c>char</c> /
        /// <c>uint</c> / <c>null</c>）；不给则走推导，并补 <c>decimal</c> 的 (18,6) 兜底。
        /// </para>
        /// </summary>
        /// <param name="source">用户经 <c>Sql.Param(...)</c> 构造的载体。</param>
        /// <returns>剥掉前缀、补齐类型声明的参数节点。</returns>
        internal ParamNode AddRaw(ParamNode source)
        {
            if (source == null)
            {
                throw new ArgumentNullException("source");
            }

            string name = StripPrefix(source.Name);
            ParamNode inferred = Build(name, source.Value, null, source.ClrType);
            inferred = new ParamNode(
                inferred.Name, inferred.Value, inferred.DbType, inferred.Size,
                inferred.Precision, inferred.Scale, source.ClrType ?? inferred.ClrType);

            if (source.DbType.HasValue || source.Size.HasValue
                || source.Precision.HasValue || source.Scale.HasValue)
            {
                // ★ <b>重建节点时第 7 参（声明 CLR 类型）不能漏</b>（P39）。
                //   漏了就是「显式声明了 Size / DbType 反而把类型声明弄丢」：
                //   `Sql.Param<string>("n", null, null, 50, null, null)` 的值是 null，
                //   类型本来只可能来自声明 —— 丢了之后这条语句以「无类型参数」出库，
                //   PostgreSQL 直接 42P08（could not determine data type of parameter）。
                //   触发面窄（只声明 Size、值为 null、PG），但错得没有任何提示。
                return new ParamNode(
                    name,
                    source.Value,
                    source.DbType.HasValue ? source.DbType : inferred.DbType,
                    source.Size.HasValue ? source.Size : inferred.Size,
                    source.Precision.HasValue ? source.Precision : inferred.Precision,
                    source.Scale.HasValue ? source.Scale : inferred.Scale,
                    source.ClrType ?? inferred.ClrType);
            }

            return inferred;
        }

        /// <summary>
        /// 剥掉参数名上的前缀（<c>@qty</c> / <c>:qty</c> → <c>qty</c>）。
        /// <para>
        /// 沿用 <c>ProcBuilder</c> 的既有惯例：片段正文是方言专有的，载体名按<b>逻辑名</b>存，
        /// 物理前缀统一由 <c>IDialect.ParameterPrefix</c> 在渲染期决定。
        /// </para>
        /// </summary>
        private static string StripPrefix(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return name;
            }

            int cursor = 0;
            while (cursor < name.Length && (name[cursor] == '@' || name[cursor] == ':'))
            {
                cursor++;
            }

            return cursor == 0 ? name : name.Substring(cursor);
        }

        /// <summary>
        /// 按逻辑名造参数节点（两种编号空间共用）：推导声明类型与精度/标度。
        /// </summary>
        private ParamNode Build(string name, object value, ColumnInfo column, Type declaredClrType)
        {
            DbType? dbType = null;
            int? size = null;
            byte? precision = null;
            byte? scale = null;

            if (column != null)
            {
                if (column.Length > 0)
                {
                    size = column.Length;
                }

                if (column.Precision > 0)
                {
                    precision = (byte)column.Precision;
                }

                if (column.Scale > 0)
                {
                    scale = (byte)column.Scale;
                }
            }

            // 列未给精度时的兜底：decimal 按文档缺省 (18,6)。
            // 不给 Scale 的部分 ADO.NET 版本会按 0 截断（0.125 → 0.13），是静默丢精度。
            Type valueType = value == null ? null : value.GetType();
            // D214：值的运行时类型 → 表达式静态类型 → 列类型，依次退化。
            // 「静态类型」这一步专为空值准备：`null` 常量既没值类型也没列元数据，
            // 少了它就只能以无类型参数出库（PG 直接 42P08）。
            Type nakedType = TypeRegistry.StripNullable(
                valueType ?? declaredClrType ?? (column == null ? null : column.ClrType));

            // ★ D191：[Column(DbType = "varchar")] 的类型串**真的生效**。
            //   在此之前这个属性在本层根本没被读过（**当时**那里只有一句 TODO，现已实现）—— 写了不生效也不报错，
            //   静默退回白名单推导（string → DbType.String），用户无法发现。
            //   真库实测（五引擎）：varchar / varchar(50) / citext / 未声明 四种写法的参数声明类型
            //   完全一样。显式声明**优先于**白名单推导（它本来就是补盲区的逃生舱）。
            if (column != null && !string.IsNullOrEmpty(column.ExplicitDbType))
            {
                // TimeSpan 的载体不由 DbType 表达（PG 是 interval、Oracle 是 INTERVAL DAY TO SECOND），
                // 它有自己的开关；这里若照字面映射成 Time 会被执行层当成「时刻语义」，
                // 在非 SQL Server 上抛一句牛头不对马嘴的「StoreTimeSpanAsTime 只在 SQL Server 有意义」。
                if (nakedType == typeof(TimeSpan))
                {
                    throw new NotSupportedException(
                        "列 " + column.ColumnName + " 是 TimeSpan，而 [Column(DbType = \""
                        + column.ExplicitDbType + "\")] 表达不了时长（System.Data.DbType 里没有「间隔」）。"
                        + "请删掉 DbType，改用 [Column(StoreTimeSpanAsTime = true)] 声明「按时刻绑定」"
                        + "（仅 SQL Server 有意义）；默认（不写）就是「时长」语义：SS/SQLite 存 ticks、"
                        + "PG 存 interval、Oracle 存 INTERVAL DAY TO SECOND、MySQL 存 time(6)。",
                        "Column.DbType",
                        null,
                        null);
                }

                dbType = ExplicitDbTypeMap.Resolve(
                    column.ExplicitDbType, column.ColumnName, ref size, ref precision, ref scale);
            }

            // ulong 的载体是 decimal（P37）：必须显式给 20/0 ——
            // 驱动对 decimal 的默认精度是 18,6，而 ulong.MaxValue 是 20 位整数：
            // 不声明就会在**绑定期**溢出，或者在 6 位小数上被舍入。
            if (nakedType == typeof(ulong))
            {
                if (!precision.HasValue)
                {
                    precision = 20;
                }

                if (!scale.HasValue)
                {
                    scale = 0;
                }
            }

            if (nakedType == typeof(decimal))
            {
                if (!precision.HasValue)
                {
                    precision = 18;
                }

                if (!scale.HasValue)
                {
                    scale = 6;
                }
            }

            // 参数声明类型：**用户显式声明 > 白名单推导**；推不出就不声明、交给 ADO.NET。
            //
            // 白名单是「常见 CLR 类型 → 中立 DbType」的缺省映射，它有两个盲区：
            // ① 方言差异（string 究竟该是 String 还是 AnsiString，取决于列是 nvarchar 还是 varchar）；
            // ② 白名单外的类型。这两类都由上面的 [Column(DbType = …)] 兜（D191）。
            if (!dbType.HasValue && nakedType != null)
            {
                DbType resolved;
                if (TypeRegistry.TryResolve(nakedType, out resolved))
                {
                    dbType = resolved;
                }
            }

            // D180：TimeSpan 列的「时刻语义」开关 —— 用 DbType.Time 通知方言按 time 绑定
            // （只有 SQL Server 认这一位；其余方言在 ParameterBinder 里显式否决）。
            if (nakedType == typeof(TimeSpan) && column != null && column.StoreTimeSpanAsTime)
            {
                dbType = DbType.Time;
            }

            // ★ D191：**声明了长度就不许静默截断**。
            //   判据与报错文案收在 ColumnLengthGuard 一处（P43）—— 批量通道（DataTable / COPY /
            //   数组绑定）也要用同一份判据，否则「Execute() 构建期否决、ExecuteBulk() 静默截断」。
            ColumnLengthGuard.Require(size, column == null ? null : column.ColumnName, value);

            // D183：把「声明时的 CLR 类型」一起带下去 —— 空值时它是判断形态的唯一线索
            // （TimeSpan 与 long 的中立声明都是 Int64，仅凭 DbType 分不开）。
            ParamNode node = new ParamNode(
                name, value, dbType, size, precision, scale,
                declaredClrType ?? (column == null ? null : column.ClrType));
            return node;
        }
    }
}
