using System;
using System.Data;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <c>[Column(DbType = …)]</c> 的探针实体：一列一种写法，用来观察<b>参数声明类型</b>。
    /// </summary>
    [Table("t_dbt", Schema = "dbo")]
    public class ExplicitDbTypeProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>对照：不写 <c>DbType</c>（走白名单推导 → <c>DbType.String</c>）。</summary>
        [Column(Name = "plain")]
        public string Plain { get; set; }

        /// <summary>非 Unicode 变长串。</summary>
        [Column(Name = "ansi", DbType = "varchar")]
        public string Ansi { get; set; }

        /// <summary>Unicode 变长串。</summary>
        [Column(Name = "unicode", DbType = "nvarchar")]
        public string Unicode { get; set; }

        /// <summary>带长度的类型串。</summary>
        [Column(Name = "sized", DbType = "varchar(50)")]
        public string Sized { get; set; }

        /// <summary>带精度 / 标度的类型串。</summary>
        [Column(Name = "amount", DbType = "decimal(18,6)")]
        public decimal Amount { get; set; }

        /// <summary>GUID 列（<c>string</c> 写法的方言别名）。</summary>
        [Column(Name = "key_col", DbType = "uniqueidentifier")]
        public Guid Key { get; set; }

        /// <summary>二进制列。</summary>
        [Column(Name = "blob_col", DbType = "varbinary")]
        public byte[] Blob { get; set; }

        /// <summary>日期时间列（<c>datetime2</c> 才能保住毫秒）。</summary>
        [Column(Name = "stamp", DbType = "datetime2")]
        public DateTime Stamp { get; set; }

        /// <summary>直接写 <see cref="DbType"/> 枚举名。</summary>
        [Column(Name = "enum_name", DbType = "AnsiString")]
        public string EnumName { get; set; }

        /// <summary>PostgreSQL 的大小写不敏感串。</summary>
        [Column(Name = "citext_col", DbType = "citext")]
        public string CiText { get; set; }

        /// <summary>Oracle 带单位后缀的写法。</summary>
        [Column(Name = "ora_sized", DbType = "varchar2(30 CHAR)")]
        public string OracleSized { get; set; }
    }

    /// <summary>类型名不认识：构建期必须抛，而不是静默退回白名单。</summary>
    [Table("t_dbt_bad", Schema = "dbo")]
    public class UnknownDbTypeProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>拼错的类型名。</summary>
        [Column(Name = "s", DbType = "varchr")]
        public string S { get; set; }
    }

    /// <summary>刻意的歧义名（<c>float</c> / <c>timestamp</c>）：宁可抛也不猜。</summary>
    [Table("t_dbt_ambig", Schema = "dbo")]
    public class AmbiguousDbTypeProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>歧义类型名。</summary>
        [Column(Name = "s", DbType = "timestamp")]
        public DateTime S { get; set; }
    }

    /// <summary><c>Length</c> 与类型串里的长度自相矛盾。</summary>
    [Table("t_dbt_conflict", Schema = "dbo")]
    public class ConflictingLengthProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>两处长度不一致。</summary>
        [Column(Name = "s", Length = 100, DbType = "varchar(50)")]
        public string S { get; set; }
    }

    /// <summary>时长列上写 <c>DbType</c>：表达不了，必须给出正确的替代开关。</summary>
    [Table("t_dbt_span", Schema = "dbo")]
    public class SpanDbTypeProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>时长列。</summary>
        [Column(Name = "dur", DbType = "interval")]
        public TimeSpan Duration { get; set; }
    }

    /// <summary>声明了 <c>Length</c> 但值比它长：驱动会静默截断，必须构建期否决。</summary>
    [Table("t_dbt_len", Schema = "dbo")]
    public class OverflowingLengthProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>声明长度 10。</summary>
        [Column(Name = "s", Length = 10)]
        public string S { get; set; }
    }

    /// <summary>
    /// <b><c>[Column(DbType = "…")]</c> 真的生效</b>（D191）。
    /// <para>
    /// <b>修复前的实测</b>（五引擎真库，2026-11-09）：<c>varchar</c> / <c>varchar(50)</c> /
    /// <c>citext</c> / 不写 <c>DbType</c> —— <b>四种写法的参数声明类型完全一样</b>（都是
    /// <c>DbType.String</c>）。也就是说这个属性写了不生效、也不报错，静默退回白名单推导，
    /// 用户没有任何办法发现它被吞掉了。
    /// </para>
    /// <para>
    /// <b>断言口径</b>：看 <c>ToRendered().Parameters</c> —— 那是交给 ADO.NET 的<b>最终规格</b>
    /// （驱动只认它），比断言 SQL 文本更贴近「真的生效」。映射与方言无关，故五家期望相同；
    /// 但每条仍在五方言上跑一遍，防止将来有人在某个 provider 里把声明改写掉。
    /// </para>
    /// </summary>
    public class ExplicitDbTypeTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer":
                    return new SqlServerDialect();
                case "PostgreSql":
                    return new PostgreSqlDialect();
                case "MySql":
                    return new MySqlDialect();
                case "Oracle":
                    return new OracleDialect();
                case "Sqlite":
                    return new SqliteDialect();
                default:
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static RenderedSql Render<T>(
            string dialectName, Func<IFrom<T>, ITerminal<int>> build)
            where T : class
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<T>()).ToRendered();
            }
        }

        private static ParameterSpec SingleParam<T>(
            string dialectName, Func<IFrom<T>, ITerminal<int>> build)
            where T : class
        {
            RenderedSql rendered = Render(dialectName, build);
            Assert.Single(rendered.Parameters);
            return rendered.Parameters[0];
        }

        /// <summary>
        /// <b>varchar → AnsiString</b>：这是本属性存在的首要理由。
        /// <para>
        /// SQL Server 上「<c>varchar</c> 列 vs <c>nvarchar</c> 参数」会把<b>列</b>隐式转成
        /// <c>nvarchar</c>（索引失效、排序规则也变了），声明成 <c>AnsiString</c> 才是同型比较。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_varchar映射到AnsiString(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(dialectName, x => x.Where(o => o.Ansi == "abc").Select(o => o.Id));

            Assert.Equal(DbType.AnsiString, spec.DbType);
            Assert.Null(spec.Size);
        }

        /// <summary><c>nvarchar</c> → <c>DbType.String</c>（Unicode），与不写的<b>效果相同</b>。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_nvarchar映射到String(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(dialectName, x => x.Where(o => o.Unicode == "abc").Select(o => o.Id));

            Assert.Equal(DbType.String, spec.DbType);
        }

        /// <summary>
        /// <b>对照</b>：不写 <c>DbType</c> 时仍是白名单推导（<c>string</c> → <c>String</c>）——
        /// 证明上面两条的差异确实来自类型串，而不是别的地方改了默认。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 未声明时仍是白名单推导(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(dialectName, x => x.Where(o => o.Plain == "abc").Select(o => o.Id));

            Assert.Equal(DbType.String, spec.DbType);
            Assert.Null(spec.Size);
        }

        /// <summary>
        /// 类型串里的长度会补进 <c>Size</c>（仅当 <c>Length</c> 没给）——
        /// 否则 <c>varchar(50)</c> 的 50 又变成「写了不生效」。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串里的长度补进Size(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(dialectName, x => x.Where(o => o.Sized == "abc").Select(o => o.Id));

            Assert.Equal(DbType.AnsiString, spec.DbType);
            Assert.Equal(50, spec.Size);
        }

        /// <summary>Oracle 的 <c>VARCHAR2(30 CHAR)</c>：长度照取，单位后缀忽略。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_Oracle单位后缀不影响长度(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(
                dialectName, x => x.Where(o => o.OracleSized == "abc").Select(o => o.Id));

            Assert.Equal(DbType.AnsiString, spec.DbType);
            Assert.Equal(30, spec.Size);
        }

        /// <summary>
        /// <b><c>decimal(18,6)</c> 的精度与标度必须带下去</b>：只声明 <c>Decimal</c> 而不给
        /// <c>Scale</c> 时，部分 ADO.NET 版本按 0 截断（0.125 → 0.13，V15 §2.4.1 坑 2）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_decimal的精度与标度(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(
                dialectName, x => x.Where(o => o.Amount == 1.5m).Select(o => o.Id));

            Assert.Equal(DbType.Decimal, spec.DbType);
            Assert.Equal((byte?)18, spec.Precision);
            Assert.Equal((byte?)6, spec.Scale);
        }

        /// <summary>
        /// <c>uniqueidentifier</c> → <c>Guid</c>；<b>Oracle 归一到 <c>String</c></b> ——
        /// 它在真库里落成 <c>VARCHAR2(36)</c>，驱动也得按 36 字符字符串绑
        /// （<c>OracleRenderer</c> 会把值 <c>ToString()</c> 一起换掉）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", DbType.Guid)]
        [InlineData("PostgreSql", DbType.Guid)]
        [InlineData("MySql", DbType.Guid)]
        [InlineData("Sqlite", DbType.Guid)]
        [InlineData("Oracle", DbType.String)]
        public void 类型串_Guid按方言落点(string dialectName, DbType expected)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(
                dialectName, x => x.Where(o => o.Key == Guid.Empty).Select(o => o.Id));

            Assert.Equal(expected, spec.DbType);
        }

        /// <summary>
        /// <c>datetime2</c> 的落点<b>随方言</b>：四家保持 <c>DateTime2</c>，
        /// <b>Oracle 归一到 <c>DateTime</c></b> —— <c>OracleParameter</c> 的 <c>DbType</c>
        /// setter 直接拒收 <c>DateTime2</c>（<c>ArgumentException</c>），它用 <c>DATE</c> 承载。
        /// 这条同时说明：<b>类型串是「声明」，最终形态仍归 provider 适配</b>（D38 的老口径）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", DbType.DateTime2)]
        [InlineData("PostgreSql", DbType.DateTime2)]
        [InlineData("MySql", DbType.DateTime2)]
        [InlineData("Sqlite", DbType.DateTime2)]
        [InlineData("Oracle", DbType.DateTime)]
        public void 类型串_datetime2按方言落点(string dialectName, DbType expected)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(
                dialectName,
                x => x.Where(o => o.Stamp == new DateTime(2024, 1, 1)).Select(o => o.Id));

            Assert.Equal(expected, spec.DbType);
        }

        /// <summary>
        /// <c>varbinary</c> → <c>Binary</c>。<b>Oracle 不参与</b>：它的 BLOB 不能按值比较
        /// （<c>ORA-00932</c>，D178 的 <c>BinaryComparisonGuard</c> 在构建期就否决），
        /// 那条限制与类型串无关，别在这个用例里混进来 —— 二进制的写入路径由真库用例覆盖。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void 类型串_二进制生效(string dialectName)
        {
            byte[] payload = new byte[] { 1, 2, 3 };

            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(
                dialectName, x => x.Where(o => o.Blob == payload).Select(o => o.Id));

            Assert.Equal(DbType.Binary, spec.DbType);
        }

        /// <summary>直接写 <c>DbType</c> 的枚举名也认（<c>AnsiString</c> → <c>AnsiString</c>）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_可直接写DbType枚举名(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(
                dialectName, x => x.Where(o => o.EnumName == "abc").Select(o => o.Id));

            Assert.Equal(DbType.AnsiString, spec.DbType);
        }

        /// <summary><c>citext</c> → <c>String</c>（PG 的大小写不敏感串，不是 AnsiString）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_citext映射到String(string dialectName)
        {
            ParameterSpec spec = SingleParam<ExplicitDbTypeProbe>(
                dialectName, x => x.Where(o => o.CiText == "abc").Select(o => o.Id));

            Assert.Equal(DbType.String, spec.DbType);
        }

        // ─────────────────────────── 构建期否决 ───────────────────────────

        /// <summary>
        /// <b>不认识的名字必须抛</b>，不能静默退回白名单 —— 否则又回到「写了不生效」。
        /// 报文要点名可用写法，以及刻意不收 <c>float</c> / <c>timestamp</c> 的原因。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_不认识的名字构建期抛(string dialectName)
        {
            WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    Render<UnknownDbTypeProbe>(
                        dialectName, x => x.Where(o => o.S == "abc").Select(o => o.Id));
                });

            Assert.Equal("Column.DbType", error.Feature);
            Assert.Contains("varchr", error.Message);
            Assert.Contains("varchar", error.Message);
        }

        /// <summary>
        /// <b>歧义名不猜</b>：<c>timestamp</c> 在 SQL Server 是 <c>rowversion</c> 字节串、
        /// 在 PG/Oracle 是日期时间；<c>float</c> 在两家的精度也不同。猜错会静默改类型。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_歧义名构建期抛(string dialectName)
        {
            WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    Render<AmbiguousDbTypeProbe>(
                        dialectName, x => x.Where(o => o.S < new DateTime(2024, 1, 1)).Select(o => o.Id));
                });

            Assert.Equal("Column.DbType", error.Feature);
            Assert.Contains("timestamp", error.Message);
        }

        /// <summary><c>Length</c> 与类型串里的长度不一致时抛 —— 不替用户猜哪个是对。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 类型串_与Length冲突时抛(string dialectName)
        {
            WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    Render<ConflictingLengthProbe>(
                        dialectName, x => x.Where(o => o.S == "abc").Select(o => o.Id));
                });

            Assert.Equal("Column.DbType", error.Feature);
            Assert.Contains("100", error.Message);
            Assert.Contains("50", error.Message);
        }

        /// <summary>
        /// <b>时长列不许写 <c>DbType</c></b>：<c>DbType</c> 里没有「间隔」，照字面映射成
        /// <c>Time</c> 会被执行层当成「时刻语义」，在非 SQL Server 上报一句牛头不对马嘴的错。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 时长列写DbType构建期抛并指向StoreTimeSpanAsTime(string dialectName)
        {
            WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    Render<SpanDbTypeProbe>(
                        dialectName, x => x.Where(o => o.Duration > TimeSpan.Zero).Select(o => o.Id));
                });

            Assert.Equal("Column.DbType", error.Feature);
            Assert.Contains("StoreTimeSpanAsTime", error.Message);
        }

        /// <summary>
        /// <b>声明长度小于值长度 ⇒ 构建期抛</b>（D191）。
        /// <para>
        /// 真库实测（五引擎，2026-11-09）：<c>[Column(Length = 10)]</c> 配 34 字符的值 ——
        /// SQL Server / PostgreSQL / Oracle / SQLite 都<b>只存进前 10 个字符且不报错</b>
        /// （驱动按 <c>Size</c> 截断），只有 MySQL 忽略 <c>Size</c>。
        /// 也就是说这条守卫修的是一个<b>静默丢数据</b>的既有缺陷。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 长度小于值长度时构建期抛(string dialectName)
        {
            string tooLong = new string('x', 34);

            WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    Render<OverflowingLengthProbe>(
                        dialectName, x => x.Where(o => o.S == tooLong).Select(o => o.Id));
                });

            Assert.Equal("Column.Length", error.Feature);
            Assert.Contains("34", error.Message);
            Assert.Contains("10", error.Message);
        }

        /// <summary>值长度恰好等于声明长度时不拦（边界是「大于」，不是「大于等于」）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 长度等于值长度时放行(string dialectName)
        {
            string exact = new string('x', 10);

            ParameterSpec spec = SingleParam<OverflowingLengthProbe>(
                dialectName, x => x.Where(o => o.S == exact).Select(o => o.Id));

            Assert.Equal(10, spec.Size);
        }
    }
}
