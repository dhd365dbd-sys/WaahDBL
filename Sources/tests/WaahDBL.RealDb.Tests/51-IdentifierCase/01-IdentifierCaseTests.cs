using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.IdentifierCase
{
    /// <summary>Oracle 专用的探针表（`[Table]` 写<b>大写</b>，因为无引号建表会被 Oracle 折叠成大写）。</summary>
    [Table("CASEUP_PROBE")]
    public class CaseProbeUpper
    {
        public int Id { get; set; }
    }

    /// <summary>PostgreSQL 用的探针表（无引号建表 → 存成<b>小写</b>）。</summary>
    [Table("caseup_probe", Schema = RealDbTargets.TestSchema)]
    public class CaseProbeLower
    {
        public int Id { get; set; }
    }

    /// <summary>
    /// <b>标识符大小写</b>（D286）—— 锁住 Oracle 特有的"引号内大小写敏感"。
    /// <para>
    /// <b>问题</b>：Oracle 会把<b>未加引号</b>的标识符折叠为<b>大写</b>（<c>CREATE TABLE orders</c> ⇒ 存成
    /// <c>ORDERS</c>）；而本库的 <c>QuoteIdentifier</c> 一律用<b>双引号</b>包裹且<b>保留原大小写</b>。
    /// 于是 <c>[Table("orders")]</c> 会渲染成 <c>FROM "orders"</c> —— <b>找不到那张表</b>（ORA-00942）。
    /// </para>
    /// <para>
    /// <b>这不是 bug，是约定</b>：本库"恒等、不猜约定"——不擅自把用户给的名字转大写。
    /// 代价是 Oracle 用户必须<b>按库里实际存的名字</b>写 <c>[Table]</c>（也就是通常的大写）。
    /// </para>
    /// <para>
    /// <b>本库自己建的表不受影响</b>：<c>TempTable</c> 建表时用的就是 <c>"小写名"</c>，与查询侧一致。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class IdentifierCaseTests
    {
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_无引号建表存成大写_大写Table能查到()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                try { db.Ado.ExecuteSql("DROP TABLE \"CASEUP_PROBE\""); } catch { }

                try
                {
                    // 无引号建表 ⇒ Oracle 折叠为大写
                    db.Ado.ExecuteSql("CREATE TABLE CASEUP_PROBE (id INT)");
                    db.Ado.ExecuteSql("INSERT INTO CASEUP_PROBE (id) VALUES (7)");

                    // 大写 [Table] ⇒ 渲染成 FROM "CASEUP_PROBE" ⇒ 命中
                    long count = db.From<CaseProbeUpper>("t").Count();
                    Assert.Equal(1L, count);
                }
                finally
                {
                    try { db.Ado.ExecuteSql("DROP TABLE \"CASEUP_PROBE\""); } catch { }
                }
            }
        }

        [RealDbFact(DbEngine.PostgreSql)]
        public void Postgres_无引号建表存成小写_小写Table能查到()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                try { db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.TestSchema + ".caseup_probe"); } catch { }

                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + RealDbTargets.TestSchema + ".caseup_probe (id INT)");
                    db.Ado.ExecuteSql("INSERT INTO " + RealDbTargets.TestSchema + ".caseup_probe (id) VALUES (7)");

                    long count = db.From<CaseProbeLower>("t").Count();
                    Assert.Equal(1L, count);
                }
                finally
                {
                    try { db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.TestSchema + ".caseup_probe"); } catch { }
                }
            }
        }
    }
}
