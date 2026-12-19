using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ParameterBinding
{
    /// <summary>
    /// <b>「显式声明了类型/长度就等于把声明 CLR 类型弄丢」的端到端验证</b>（P39）。
    /// <para>
    /// <b>缺陷形态</b>：<c>ParameterCollector.AddRaw</c> 在用户显式声明
    /// <c>DbType</c> / <c>Size</c> / <c>Precision</c> / <c>Scale</c> 时会<b>重建</b>参数节点，
    /// 重建时漏掉第 7 参（声明 CLR 类型）⇒ <c>ClrType</c> 变 <c>null</c>。
    /// </para>
    /// <para>
    /// <b>为什么声明类型不能丢</b>：它是<b>空值</b>时判断形态的唯一线索。Oracle 把
    /// <c>TimeSpan</c> / <c>TimeOnly</c> 都落成 <c>INTERVAL DAY TO SECOND</c>，而中立声明是
    /// <c>DbType.Int64</c>（ticks）/ <c>Time</c> —— 只有 CLR 类型能告诉驱动「这是间隔」。
    /// </para>
    /// <para>
    /// ★ <b>关于「PG 报 42P08」的实测更正</b>：原始报告举的是 PostgreSQL。真库探过 6 个
    /// 无类型约束位置（<c>@n IS NULL</c> / <c>COALESCE</c> / <c>LENGTH</c> / <c>@n = @n</c> /
    /// <c>CAST</c> / <c>CASE WHEN</c>），<b>在丢声明类型的情况下全部正常执行</b> ——
    /// 因为只要声明了 <c>Size</c>，Npgsql 就把空值参数按 <c>text</c> 处理。
    /// 真正可复现的是 <b>Oracle</b>：<c>ORA-00932 数据类型不一致：应为 INTERVAL DAY TO SECOND,
    /// 但却获得 NUMBER</c>（见下面两条用例的对照）。
    /// </para>
    /// </summary>
    public class ExplicitDeclarationKeepsClrTypeTests
    {
        private const string TableName = "smoke_span_param";

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class SpanParamRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "span")]
            public TimeSpan Span { get; set; }
        }

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        private static void DropQuietly(WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE " + Rel(DbEngine.Oracle)
                    + "'; EXCEPTION WHEN OTHERS THEN NULL; END;");
            }
            catch
            {
                // 清理失败不顶原始异常。
            }
        }

        private static void Prepare(WaahDBLContext db)
        {
            DropQuietly(db);

            db.Ado.ExecuteSql("CREATE TABLE " + Rel(DbEngine.Oracle)
                + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"span\" INTERVAL DAY TO SECOND NOT NULL)");
            db.Ado.ExecuteSql("INSERT INTO " + Rel(DbEngine.Oracle)
                + " (\"id\", \"span\") VALUES (1, INTERVAL '01:30:00' HOUR TO SECOND)");
        }

        /// <summary>
        /// <b>空值时长参数 + 显式声明 DbType</b>：这条语句以前直接 <c>ORA-00932</c>。
        /// <para>
        /// 显式声明 <c>DbType.Int64</c>（时长在 Oracle 上的「中立声明」）会走重建分支。
        /// 声明类型丢了以后，Oracle 的空值补型钩子（按 CLR 类型补 <c>OracleDbType.IntervalDS</c>）
        /// 认不出这是间隔 ⇒ 参数按 NUMBER 出库，与 INTERVAL 列比较直接类型不一致。
        /// </para>
        /// <para>空值永远不满足 <c>&gt;</c>，所以结果为空 —— 那正好说明语句被 Oracle <b>接受</b>了。</para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void 时长空值_显式声明DbType_不再ORA_00932()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                Prepare(db);

                try
                {
                    List<SpanParamRow> rows = db.From<SpanParamRow>("s")
                        .Where(s => Sql.Raw<bool>("\"span\" > @n",
                            Sql.Param<TimeSpan?>("n", null, System.Data.DbType.Int64, null, null, null)))
                        .ToList();

                    Assert.Empty(rows);
                }
                finally
                {
                    DropQuietly(db);
                }
            }
        }

        /// <summary>
        /// <b>对照组：不声明任何类型</b>，本来就走推断分支、声明类型一直没丢 —— 它必须始终能跑。
        /// <para>两条一起看，才能说明差异出在「重建节点」这一步，而不是 Oracle 本身不接受空值时长。</para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void 时长空值_无显式声明_一直能跑()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                Prepare(db);

                try
                {
                    List<SpanParamRow> rows = db.From<SpanParamRow>("s")
                        .Where(s => Sql.Raw<bool>("\"span\" > @n", Sql.Param<TimeSpan?>("n", null)))
                        .ToList();

                    Assert.Empty(rows);
                }
                finally
                {
                    DropQuietly(db);
                }
            }
        }
    }
}
