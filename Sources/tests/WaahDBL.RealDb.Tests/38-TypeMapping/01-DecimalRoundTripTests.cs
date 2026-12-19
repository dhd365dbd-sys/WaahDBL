using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TypeMapping
{
    /// <summary>
    /// decimal 往返用的表：<c>waahdbltest.smoke_dec</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_dec</c>）。
    /// <para>
    /// 列类型按方言取各自的「十进制」：<c>decimal(18,6)</c> / <c>numeric(18,6)</c> /
    /// <c>NUMBER(18,6)</c> / SQLite 的 <c>NUMERIC</c>（无精度概念，落库是 REAL）。
    /// </para>
    /// </summary>
    [Table("smoke_dec", Schema = RealDbTargets.TestSchema)]
    public class SmokeDecRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测小数列（精度 18、标度 6 —— 与参数元数据一致，避免「列宽 vs 参数宽」两件事混在一起）。</summary>
        [Column(Name = "amt", Precision = 18, Scale = 6)]
        public decimal Amt { get; set; }
    }

    /// <summary>
    /// <b>decimal 的往返与精度边界（先写用例、再决定改法 —— 本轮只取证）</b>。
    /// <para>
    /// 这一组刻意<b>只断言「五家应当一致」</b>，不预判哪家会坏：
    /// 有分歧就是发现，没分歧就是守住。
    /// </para>
    /// <para>
    /// 已知的设计边界（写在这里以免被误当成缺陷）：SQLite 没有十进制类型，本库把
    /// <c>decimal</c> 按 REAL 存（<see cref="WaahDBL.Dialect.IDecimalStorageDialect"/>），
    /// 因此<b>有效数字超过 double 精度（约 15–16 位）的值必然失真</b>。
    /// 下面第 3 条就是用来量出这条边界到底在哪、失真是多少。
    /// </para>
    /// </summary>
    public class DecimalRoundTripTests
    {
        private const string TableName = "smoke_dec";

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

        /// <summary>
        /// <b>6 位小数精确往返</b>：<c>1234.567890</c> 写进去、读回来必须一模一样。
        /// <para>有效数字 10 位，落在 double 能精确表达的范围内 —— 五家都该过。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 六位小数_精确往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                decimal value = 1234.567890m;
                db.InsertInto<SmokeDecRow>().Values(new List<SmokeDecRow>
                {
                    new SmokeDecRow { Id = 1, Amt = value }
                }).Execute();

                decimal read = db.From<SmokeDecRow>().Where(x => x.Id == 1).Select(x => x.Amt).Single();

                Assert.Equal(value, read);
            });
        }

        /// <summary>
        /// <b>负数与最小刻度</b>：<c>-0.000001</c>（最小标度）往返。
        /// <para>这条防的是「符号丢失」与「标度被当 0 截断」（后者会让它变成 0）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 负数最小刻度_精确往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                decimal value = -0.000001m;
                db.InsertInto<SmokeDecRow>().Values(new List<SmokeDecRow>
                {
                    new SmokeDecRow { Id = 1, Amt = value }
                }).Execute();

                decimal read = db.From<SmokeDecRow>().Where(x => x.Id == 1).Select(x => x.Amt).Single();

                Assert.Equal(value, read);
            });
        }

        /// <summary>
        /// <b>18 位有效数字（12 位整数 + 6 位小数）</b>：列宽刚好装得下。
        /// <para>
        /// <b>四家精确往返</b>（真十进制）；<b>SQLite 在绑定期被拒绝</b>（D178）——
        /// 它把小数按 REAL（IEEE 双精度）存，只有约 15–16 位有效数字。实测写入
        /// <c>123456789012.123456</c> 读回是 <c>123456789012.123</c>：不报错、不告警。
        /// 本库现在的口径是「宁可在绑定期抛，也不静默丢精度」，报文给出三条出路
        /// （存字符串 / 放大成整数 / 自己先转 double）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 十八位有效数字_四家精确_SQLite绑定期拒绝(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                decimal value = 123456789012.123456m;

                if (db.Dialect is WaahDBL.Dialect.IDecimalStorageDialect
                    && ((WaahDBL.Dialect.IDecimalStorageDialect)db.Dialect).StoresDecimalAsReal)
                {
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.InsertInto<SmokeDecRow>().Values(new List<SmokeDecRow>
                        {
                            new SmokeDecRow { Id = 1, Amt = value }
                        }).Execute();
                    });

                    Assert.Contains("有效数字", ex.Message);
                    return;
                }

                db.InsertInto<SmokeDecRow>().Values(new List<SmokeDecRow>
                {
                    new SmokeDecRow { Id = 1, Amt = value }
                }).Execute();

                decimal read = db.From<SmokeDecRow>().Where(x => x.Id == 1).Select(x => x.Amt).Single();

                Assert.Equal(value, read);
            });
        }

        /// <summary>
        /// <b>能精确表示的 18 位值照常放行</b>（对照组）：<c>1000000000000000000</c> 是 19 位，
        /// 但 double 能精确表示（2^18 × 5^18）⇒ SQLite 也不该被拦。
        /// <para>这条防的是「把守卫写成按位数硬卡」——那会误杀一批本来准确的值。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 可精确表示的大整数_不被守卫误杀(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                // 注意：列是 decimal(18,6)，整数部分最多 12 位 —— 这里改用「12 位整数 + 0 位小数」
                // 且能被 double 精确表示的值（12 位整数都在 2^53 内）。
                decimal value = 123456789012m;

                db.InsertInto<SmokeDecRow>().Values(new List<SmokeDecRow>
                {
                    new SmokeDecRow { Id = 1, Amt = value }
                }).Execute();

                decimal read = db.From<SmokeDecRow>().Where(x => x.Id == 1).Select(x => x.Amt).Single();

                Assert.Equal(value, read);
            });
        }

        /// <summary>
        /// <b>decimal 参数参与相等比较</b>：列里是 <c>1234.567890</c>，参数给 <c>1234.56789m</c>（5 位小数）。
        /// <para>
        /// 数值相等就必须命中 —— 这条盯的是<b>参数精度/标度声明</b>是否把值改形
        /// （历史上「不给 Scale ⇒ 驱动按 0 截断」是真实坑）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 参数相等比较_数值相等即命中(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeDecRow>().Values(new List<SmokeDecRow>
                {
                    new SmokeDecRow { Id = 1, Amt = 1234.567890m },
                    new SmokeDecRow { Id = 2, Amt = 99.000000m }
                }).Execute();

                Assert.Equal(1L, db.From<SmokeDecRow>().Where(x => x.Amt == 1234.56789m).Count());
            });
        }

        /// <summary>
        /// <b>小数参数参与范围比较</b>：<c>Amt &gt; 100.5m</c> 命中第 1 行。
        /// <para>范围比较比相等宽松（不会被末位标度差卡住），用来区分「比较错」与「取值错」。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 参数范围比较(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeDecRow>().Values(new List<SmokeDecRow>
                {
                    new SmokeDecRow { Id = 1, Amt = 1234.567890m },
                    new SmokeDecRow { Id = 2, Amt = 99.000000m }
                }).Execute();

                // 标量投影没有可排序的列（ProjectionBuilder 会否决），排序在内存里做 ——
                // 本用例要证的是「筛选对不对」，不是「排序对不对」。
                int[] ids = db.From<SmokeDecRow>().Where(x => x.Amt > 100.5m)
                    .Select(x => x.Id).ToList().OrderBy(x => x).ToArray();

                Assert.Equal(new[] { 1 }, ids);
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [amt] decimal(18,6) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `amt` decimal(18,6) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"amt\" NUMBER(18,6) NOT NULL)";

                case DbEngine.Sqlite:
                    // SQLite 无十进制类型：NUMERIC 亲和性会把值存成 REAL（见 IDecimalStorageDialect）。
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"amt\" NUMERIC NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"amt\" numeric(18,6) NOT NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                        break;

                    default:
                        db.Ado.ExecuteSql(engine == DbEngine.Sqlite
                            ? "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\""
                            : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定。
            }
        }
    }
}
