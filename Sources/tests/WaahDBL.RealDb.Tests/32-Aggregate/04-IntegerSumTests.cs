using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Aggregate
{
    /// <summary>
    /// <b><c>Sum</c> 在整型列上不能溢出</b>（P37）。
    /// <para>
    /// <b>缺陷形态</b>：<c>Sum</c> 的签名是 <c>decimal Sum(Expression&lt;Func&lt;T, decimal&gt;&gt;)</c>，
    /// 用户看到 <c>decimal</c> 会以为安全；而 <c>Sum(x =&gt; x.Qty)</c> 靠隐式转换编译通过，
    /// SQL 里发的仍是 <c>SUM(qty)</c> —— SQL Server 的 <c>SUM(int)</c> 返回 <b>int</b>，
    /// 合计超过 21 亿就 <c>Arithmetic overflow</c>。签名承诺的和库侧实际算的不是一回事。
    /// </para>
    /// <para>
    /// <b>为什么必须上真库</b>：SQL 文本在加宽前逐字都是 <c>SUM(qty)</c>，差异全在库自己的
    /// 类型推断里 —— 金样（文本）永远发现不了「同一句话、一种库会炸」。
    /// 这条用<b>两行各 15 亿</b>（单行放得进 int、合计 30 亿超 int）直接压这个边界。
    /// </para>
    /// <para>
    /// ★ <b>自带表，不借 <c>smoke_bom</c></b>：那张表被 20-CteSelect / 22-UpsertBulk 共用，
    /// 本类要 Recreate + 灌大值，借它就是在并行跑时互相踩（本库最不能接受的那类测试缺陷）。
    /// </para>
    /// </summary>
    public class IntegerSumTests
    {
        private const string TableName = "smoke_sum_int";

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class SumProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            /// <summary>整型列：SQL Server 的 <c>SUM(int)</c> 返回 int。</summary>
            [Column(Name = "qty_int")]
            public int QtyInt { get; set; }

            /// <summary>小数列（对照组）：加宽逻辑不该碰它。</summary>
            [Column(Name = "qty_dec", Precision = 18, Scale = 6)]
            public decimal QtyDec { get; set; }
        }

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE " + Rel(engine)
                        + " ([id] int NOT NULL PRIMARY KEY, [qty_int] int NOT NULL, [qty_dec] decimal(18,6) NOT NULL)";
                case DbEngine.PostgreSql:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"qty_int\" int NOT NULL, \"qty_dec\" decimal(18,6) NOT NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE " + Rel(engine)
                        + " (`id` int NOT NULL PRIMARY KEY, `qty_int` int NOT NULL, `qty_dec` decimal(18,6) NOT NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"qty_int\" NUMBER(10) NOT NULL,"
                        + " \"qty_dec\" NUMBER(18,6) NOT NULL)";
                default:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"qty_int\" INTEGER NOT NULL, \"qty_dec\" NUMERIC NOT NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                if (engine == DbEngine.Oracle)
                {
                    db.Ado.ExecuteSql(
                        "BEGIN EXECUTE IMMEDIATE 'DROP TABLE " + Rel(engine) + "'; "
                        + "EXCEPTION WHEN OTHERS THEN NULL; END;");
                }
                else
                {
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel(engine));
                }
            }
            catch
            {
                // 清理失败不该顶掉原始异常。
            }
        }

        /// <summary>7 行 1..7（和 28）+ 两行各 15 亿 ⇒ 整型合计 3,000,000,028；小数合计 30.0。</summary>
        private static List<SumProbeRow> BuildRows()
        {
            List<SumProbeRow> rows = new List<SumProbeRow>();

            for (int i = 1; i <= 7; i++)
            {
                rows.Add(new SumProbeRow { Id = i, QtyInt = i, QtyDec = 1.0m * i });
            }

            rows.Add(new SumProbeRow { Id = 9001, QtyInt = 1500000000, QtyDec = 1.5m });
            rows.Add(new SumProbeRow { Id = 9002, QtyInt = 1500000000, QtyDec = 1.5m });

            return rows;
        }

        /// <summary>
        /// <b>整型列求和超过 int 上限时不溢出</b>（五家真跑）。
        /// <para>加宽前 SQL Server 在这里抛
        /// <c>Arithmetic overflow error converting expression to data type int</c>。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整型列Sum_合计超过int上限也不溢出(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SumProbeRow>().Values(BuildRows()).Execute();

                    decimal sum = db.From<SumProbeRow>().Sum(x => x.QtyInt);

                    Assert.Equal(3000000028m, sum);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>decimal 列不受影响</b>（对照组）：加宽只针对整型源列，
        /// 对 decimal 列再乘一次是多余动作（也会让 SQL 变脏）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Decimal列Sum_结果不变(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SumProbeRow>().Values(BuildRows()).Execute();

                    // 1+2+…+7 = 28，再加 1.5 + 1.5 = 31.0
                    Assert.Equal(31.0m, db.From<SumProbeRow>().Sum(x => x.QtyDec));
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }
    }
}
