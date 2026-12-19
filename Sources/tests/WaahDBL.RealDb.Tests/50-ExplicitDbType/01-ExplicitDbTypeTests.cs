using System;
using System.Collections.Generic;
using System.Data;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ExplicitDbType
{
    /// <summary>
    /// <c>[Column(DbType = …)]</c> 的真库载体：<c>waahdbltest.smoke_exp_dbt</c>。
    /// <para>
    /// 列类型故意写成**窄的、生态惯用的**形态（<c>varchar(50)</c> / <c>decimal(18,6)</c> /
    /// <c>VARCHAR2(36)</c> / 二进制），这样「声明有没有真的生效」才会影响结果 ——
    /// 例如 <c>decimal</c> 的标度若没带下去，参数会被按 0 截断，等值查询直接查不到行。
    /// </para>
    /// </summary>
    [Table("smoke_exp_dbt", Schema = RealDbTargets.TestSchema)]
    public class ExplicitDbTypeRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>非 Unicode 变长串（声明 <c>varchar</c> → <c>DbType.AnsiString</c>）。</summary>
        [Column(Name = "s", DbType = "varchar")]
        public string S { get; set; }

        /// <summary>小数（声明 <c>decimal(18,6)</c>，标度必须带下去）。</summary>
        [Column(Name = "n", DbType = "decimal(18,6)")]
        public decimal N { get; set; }

        /// <summary>GUID（声明 <c>uniqueidentifier</c>；Oracle 落成 VARCHAR2(36)）。</summary>
        [Column(Name = "k", DbType = "uniqueidentifier")]
        public Guid K { get; set; }

        /// <summary>二进制（声明 <c>varbinary</c>）。</summary>
        [Column(Name = "b", DbType = "varbinary")]
        public byte[] B { get; set; }
    }

    /// <summary>
    /// <b><c>[Column(DbType = "…")]</c> 在真库上真的生效</b>（D191）。
    /// <para>
    /// <b>修复前</b>：这个属性在核心根本没被读过（<c>ParameterCollector</c> 只有一句 TODO），
    /// <c>varchar</c> / <c>citext</c> / 不写 —— 三种写法的参数声明类型都是 <c>DbType.String</c>。
    /// 方言层的金样（<c>57-ExplicitDbTypeTests</c>）已经钉住了「声明进了 <c>ParameterSpec</c>」；
    /// 这里补的是<b>端到端</b>：值按新类型真的能写进去、能按等值查回来。
    /// </para>
    /// <para>
    /// 最锋利的一条是 <c>N == 0.123456m</c>：若 <c>decimal(18,6)</c> 的标度没有带下去，
    /// 驱动会按 <c>Scale = 0</c> 把参数舍成 <c>0</c>，等值查询<b>一行都查不到</b> ——
    /// 这正是 V15 §2.4.1 记的那个坑，用结果值而不是「参数长什么样」来验。
    /// </para>
    /// </summary>
    public class ExplicitDbTypeTests
    {
        private const string TableName = "smoke_exp_dbt";

        private static readonly Guid Key = new Guid("6f9619ff-8b86-d011-b42d-00c04fc964ff");

        private static readonly byte[] Payload = new byte[] { 0, 1, 2, 250, 251, 252 };

        /// <summary><b>写入 + 读回</b>：四种声明都能落库、都能原样取回。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 类型串_写入与读回(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<ExplicitDbTypeRow>()
                    .Values(new List<ExplicitDbTypeRow>
                    {
                        new ExplicitDbTypeRow { Id = 1, S = "abc", N = 0.123456m, K = Key, B = Payload }
                    })
                    .Execute();

                ExplicitDbTypeRow row = db.From<ExplicitDbTypeRow>().Where(x => x.Id == 1).Single();

                Assert.Equal("abc", row.S);
                Assert.Equal(0.123456m, row.N);
                Assert.Equal(Key, row.K);
                Assert.Equal(Payload, row.B);
            });
        }

        /// <summary>
        /// <b>等值查询用得上新类型</b>：<c>varchar</c>（AnsiString）与
        /// <c>decimal(18,6)</c>（带标度）都要能命中。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 类型串_等值谓词命中(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<ExplicitDbTypeRow>()
                    .Values(new List<ExplicitDbTypeRow>
                    {
                        new ExplicitDbTypeRow { Id = 1, S = "abc", N = 0.123456m, K = Key, B = Payload },
                        new ExplicitDbTypeRow { Id = 2, S = "abd", N = 1.5m, K = Guid.Empty, B = Payload }
                    })
                    .Execute();

                Assert.Equal(1L, db.From<ExplicitDbTypeRow>().Where(x => x.S == "abc").Count());

                // 标度真的带下去了才会命中（Scale=0 会把 0.123456 舍成 0）。
                Assert.Equal(1L, db.From<ExplicitDbTypeRow>().Where(x => x.N == 0.123456m).Count());

                // 声明成 AnsiString **不改变列的排序规则**（那是列属性，见 D190）：
                // SQL Server / MySQL 默认大小写不敏感 ⇒ "ABC" 也命中；另三家逐字节 ⇒ 0 行。
                // 这一条同时是「类型串只影响绑定形态、不影响比较语义」的证据。
                long caseInsensitive = engine == DbEngine.SqlServer || engine == DbEngine.MySql ? 1L : 0L;
                Assert.Equal(caseInsensitive, db.From<ExplicitDbTypeRow>().Where(x => x.S == "ABC").Count());
            });
        }

        /// <summary>
        /// <b>声明真的落到参数规格上</b>（不只是「能跑」）：<c>ToRendered().Parameters</c> 是
        /// 交给 ADO.NET 的最终规格，驱动只认它。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 类型串_进入参数规格(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                RenderedSql rendered = db.From<ExplicitDbTypeRow>()
                    .Where(x => x.S == "abc")
                    .Select(x => x.Id)
                    .ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal(DbType.AnsiString, rendered.Parameters[0].DbType);

                RenderedSql scaled = db.From<ExplicitDbTypeRow>()
                    .Where(x => x.N == 0.123456m)
                    .Select(x => x.Id)
                    .ToRendered();

                Assert.Single(scaled.Parameters);
                Assert.Equal(DbType.Decimal, scaled.Parameters[0].DbType);
                Assert.Equal((byte?)18, scaled.Parameters[0].Precision);
                Assert.Equal((byte?)6, scaled.Parameters[0].Scale);
            });
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            }
            catch
            {
                // 第一次跑的时候表还不存在。
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [s] varchar(50) NULL, [n] decimal(18,6) NULL,"
                        + " [k] char(36) NULL, [b] varbinary(max) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `s` varchar(50) NULL, `n` decimal(18,6) NULL,"
                        + " `k` char(36) NULL, `b` longblob NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"s\" VARCHAR2(50) NULL,"
                        + " \"n\" NUMBER(18,6) NULL, \"k\" VARCHAR2(36) NULL, \"b\" BLOB NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"s\" TEXT NULL, \"n\" NUMERIC NULL,"
                        + " \"k\" TEXT NULL, \"b\" BLOB NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"s\" varchar(50) NULL, \"n\" decimal(18,6) NULL,"
                        + " \"k\" char(36) NULL, \"b\" bytea NULL)";
            }
        }
    }
}
