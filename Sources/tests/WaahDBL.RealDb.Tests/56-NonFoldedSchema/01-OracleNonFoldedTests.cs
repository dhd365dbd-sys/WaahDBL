using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.NonFoldedSchema
{
    /// <summary>
    /// <b>Oracle「不折叠 schema」时，限定名在每一个出口都必须是两段</b>（P47 遗留 / P49）。
    /// <para>
    /// <b>为什么需要这一组</b>：<see cref="RealDbTargets.CreateContext"/> 给 Oracle <b>一律折叠</b>
    /// （<c>CollapseSchemaIntoTablename = true</c>，原因：实体里的 schema 常量是小写，而 Oracle 用户
    /// 是大写 <c>SQLSHARPTEST</c>）。折叠把名字渲染成 <c>"schema_table"</c> <b>一个</b>标识符 ——
    /// 这条路径<b>根本不经过</b>「schema 与表名各加引用符」那段代码，于是：
    /// <list type="bullet">
    /// <item>P47 的 <c>INSERT INTO "APP.Orders"</c>（Oracle 把引号里的整个串当成一个表名 ⇒
    /// <c>ORA-00942</c>）在真库上藏了整整一轮；</item>
    /// <item>修完之后，<c>BulkInsert</c> 那条出口有了证据，但<b>其余四个出口仍然零真库证据</b> ——
    /// <c>RenderTruncate</c>、L3 的 <c>RenderUpdateFromStaging</c> / <c>RenderDeleteFromStaging</c>、
    /// 以及渲染器自带的表引用（SELECT / 单行 INSERT·UPDATE·DELETE / UPSERT 的 MERGE）。</item>
    /// </list>
    /// 本组把这几条**逐个真跑**，每一条都真的去库里找表（找不到就是 ORA-00942，不是靠断言 SQL 文本）。
    /// </para>
    /// <para>
    /// ★ <b>为什么实体自己声明大写 schema</b>：<c>[Table]</c> 里的 <c>Schema</c> 是一个被<b>加引号</b>
    /// 的标识符，Oracle 对引号内的大小写<b>敏感</b>。共享夹具写小写是为了另外四家；
    /// 本组要的是一条真限定名，所以写 <see cref="RealDbTargets.OracleSchema"/>（大写），
    /// 建表 DDL 也照同样的写法。<b>这与折叠开关无关</b>，是 Oracle 的既有事实。
    /// </para>
    /// <para>
    /// ⚠️ 只在 Oracle 上跑：其余四家的 <see cref="RealDbTargets.CreateContext"/> 本来就不折叠
    /// （SQLite 没有 schema 层，MySQL / PG / SQL Server 的 <c>schema.table</c> 一直是对的）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OracleNonFoldedTests
    {
        private const string Table = "nonfold_probe";

        /// <summary>被测实体：<b>大写</b> schema（= Oracle 里真实存在的那个 schema）。</summary>
        [Table(Table, Schema = RealDbTargets.OracleSchema)]
        public class NoFoldProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public long Id { get; set; }

            [Column(Name = "name", Length = 50)]
            public string Name { get; set; }

            [Column(Name = "qty", Precision = 18, Scale = 6)]
            public decimal Qty { get; set; }
        }

        /// <summary>建表：<c>"SQLSHARPTEST"."nonfold_probe"</c>（两段各加引用符，与库侧事实一致）。</summary>
        private static void CreateTable(WaahDBLContext db)
        {
            DropTable(db);

            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'CREATE TABLE \"" + RealDbTargets.OracleSchema + "\".\"" + Table + "\" ("
                + "\"id\" NUMBER(19) NOT NULL, \"name\" VARCHAR2(50) NOT NULL,"
                + " \"qty\" NUMBER(18,6) NOT NULL)';"
                + " EXCEPTION WHEN OTHERS THEN IF SQLCODE != -955 THEN RAISE; END IF; END;");
        }

        /// <summary>删表（幂等，ORA-00942 之外一律再抛）。</summary>
        private static void DropTable(WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + RealDbTargets.OracleSchema + "\".\"" + Table + "\"';"
                    + " EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
            }
            catch
            {
                // 清理失败不掩盖原始异常。
            }
        }

        private static List<NoFoldProbe> Rows(int count)
        {
            List<NoFoldProbe> rows = new List<NoFoldProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new NoFoldProbe { Id = 100 + i, Name = "n" + i, Qty = 10m + i });
            }

            return rows;
        }

        // ───────────── ① 渲染器：SELECT / 单行 INSERT·UPDATE·DELETE ─────────────

        /// <summary>
        /// <b>渲染器自带的表引用（与方言的 <c>RenderQualifiedTarget</c> 是两份实现）</b>：
        /// 非折叠时必须渲染成 <c>"SQLSHARPTEST"."nonfold_probe"</c>。
        /// <para>
        /// 这条覆盖 SELECT 以及单行 INSERT / UPDATE / DELETE —— 它们的表名都出自渲染器，
        /// 折叠时走的是另一个分支，所以此前在真库上从未被执行过。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void 单行四件套_非折叠模式下都能找到表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                CreateTable(db);
                try
                {
                    // INSERT（渲染器拼 INSERT INTO "SQLSHARPTEST"."nonfold_probe"）
                    db.InsertInto<NoFoldProbe>()
                        .Values(new NoFoldProbe { Id = 1, Name = "one", Qty = 1.5m })
                        .Execute();

                    // SELECT
                    NoFoldProbe read = db.From<NoFoldProbe>().Where(x => x.Id == 1).Single();
                    Assert.Equal("one", read.Name);
                    Assert.Equal(1.5m, read.Qty);

                    // UPDATE
                    int updated = db.Update<NoFoldProbe>()
                        .Set(x => x.Name, "two")
                        .Set(x => x.Qty, 2.5m)
                        .Where(x => x.Id == 1)
                        .Execute();
                    Assert.Equal(1, updated);
                    Assert.Equal("two", db.From<NoFoldProbe>().Where(x => x.Id == 1).Select(x => x.Name).Single());

                    // DELETE
                    int deleted = db.Delete<NoFoldProbe>().Where(x => x.Id == 1).Execute();
                    Assert.Equal(1, deleted);
                    Assert.Equal(0L, db.From<NoFoldProbe>().Count());
                }
                finally
                {
                    DropTable(db);
                }
            }
        }

        // ───────────── ② RenderTruncate ─────────────

        /// <summary>
        /// <c>db.Truncate&lt;T&gt;()</c> 走的是方言的 <c>RenderTruncate</c>（内部调
        /// <c>RenderQualifiedTarget</c>）—— 非折叠模式下必须命中真表。
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Truncate_非折叠模式下能找到表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                CreateTable(db);
                try
                {
                    db.InsertInto<NoFoldProbe>().Values(Rows(3)).Execute();
                    Assert.Equal(3L, db.From<NoFoldProbe>().Count());

                    db.Truncate<NoFoldProbe>();

                    Assert.Equal(0L, db.From<NoFoldProbe>().Count());
                }
                finally
                {
                    DropTable(db);
                }
            }
        }

        // ───────────── ③ UPSERT（MERGE INTO 目标表）─────────────

        /// <summary>
        /// <c>db.Upsert&lt;T&gt;()</c> 渲染成 <c>MERGE INTO "SQLSHARPTEST"."nonfold_probe" …</c> ——
        /// 目标表同样走限定名，非折叠时必须命中真表（否则 ORA-00942）。
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Upsert_非折叠模式下能找到表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                CreateTable(db);
                try
                {
                    db.Upsert<NoFoldProbe>()
                        .Values(new NoFoldProbe { Id = 1, Name = "first", Qty = 1m })
                        .Execute();

                    // 同一个主键：走 WHEN MATCHED 分支。
                    db.Upsert<NoFoldProbe>()
                        .Values(new NoFoldProbe { Id = 1, Name = "second", Qty = 2m })
                        .Execute();

                    NoFoldProbe read = db.From<NoFoldProbe>().Where(x => x.Id == 1).Single();
                    Assert.Equal("second", read.Name);
                    Assert.Equal(2m, read.Qty);
                    Assert.Equal(1L, db.From<NoFoldProbe>().Count());
                }
                finally
                {
                    DropTable(db);
                }
            }
        }

        // ───────────── ④ L3 批量 UPDATE / DELETE（staging + MERGE / IN 子查询）─────────────

        /// <summary>
        /// L3（临时表 + 单次落目标）的 UPDATE 在 Oracle 上是
        /// <c>MERGE INTO &lt;target&gt; t USING &lt;staging&gt; s …</c> —— 目标表走
        /// <c>RenderUpdateFromStaging</c>（内部调 <c>RenderQualifiedTarget</c>）。
        /// 用 <c>BulkThreshold(2)</c> 强行触发 L3，不必真灌十万行。
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void L3批量更新_非折叠模式下能找到表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                CreateTable(db);
                try
                {
                    List<NoFoldProbe> rows = Rows(5);
                    db.InsertInto<NoFoldProbe>().Values(rows).Execute();

                    foreach (NoFoldProbe row in rows)
                    {
                        row.Qty = 1000m + row.Id;
                    }

                    int updated = db.Update<NoFoldProbe>()
                        .Set(x => x.Qty)
                        .BulkThreshold(2)
                        .Values(rows)
                        .Execute();

                    Assert.Equal(5, updated);

                    foreach (NoFoldProbe row in rows)
                    {
                        decimal qty = db.From<NoFoldProbe>()
                            .Where(x => x.Id == row.Id).Select(x => x.Qty).Single();
                        Assert.Equal(1000m + row.Id, qty);
                    }
                }
                finally
                {
                    DropTable(db);
                }
            }
        }

        /// <summary>
        /// L3 的 DELETE 在 Oracle 上是 <c>DELETE FROM &lt;target&gt; WHERE id IN (SELECT … FROM &lt;staging&gt;)</c>
        /// —— 目标表走 <c>RenderDeleteFromStaging</c>。
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void L3批量删除_非折叠模式下能找到表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                CreateTable(db);
                try
                {
                    List<NoFoldProbe> rows = Rows(5);
                    db.InsertInto<NoFoldProbe>().Values(rows).Execute();

                    // 只删前 3 行，后 2 行必须留着（防「删了整表」这种假绿）。
                    int deleted = db.Delete<NoFoldProbe>()
                        .BulkThreshold(2)
                        .Values(rows.Take(3).ToList())
                        .Execute();

                    Assert.Equal(3, deleted);
                    Assert.Equal(2L, db.From<NoFoldProbe>().Count());
                    Assert.Equal(2L, db.From<NoFoldProbe>().Where(x => x.Id >= 103).Count());
                }
                finally
                {
                    DropTable(db);
                }
            }
        }

        // ───────────── ⑤ 批量 INSERT（原生通道）─────────────

        /// <summary>
        /// 批量插入的原生通道（<c>IBulkInsertDialect.BulkInsert</c>）—— P47 修的就是这一份
        /// （原先把 <c>schema + "." + table</c> 整体加引号）。已有用例在
        /// <c>09-BulkInsert/05-SchemaQualifiedBulkTargetTests</c>；这里再跑一次是为了让
        /// 「五个出口」在同一个文件里成套，改任一出口时这一组能一起红。
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void 批量插入_非折叠模式下能找到表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                CreateTable(db);
                try
                {
                    List<NoFoldProbe> rows = Rows(4);

                    db.InsertInto<NoFoldProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });

                    Assert.Equal(4L, db.From<NoFoldProbe>().Count());
                    Assert.Equal(10m, db.From<NoFoldProbe>().Where(x => x.Id == 100).Select(x => x.Qty).Single());
                }
                finally
                {
                    DropTable(db);
                }
            }
        }
    }
}
