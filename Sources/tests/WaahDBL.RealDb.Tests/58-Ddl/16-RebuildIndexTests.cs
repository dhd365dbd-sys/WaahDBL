using System;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D383：重建索引 —— 五引擎真库验证</b>。
    /// <para>
    /// 四家四种定位方式，全靠真库才证得动（项目里已经是第三次「清单的方言格子写错」）：
    /// SQL Server <c>ON &lt;表&gt;</c> 必填、PostgreSQL <b>必须全限定 schema</b>、
    /// Oracle <b>不能</b>带 <c>ON</c>、SQLite <b>不能</b>带 <c>INDEX</c>、MySQL 两者都没有。
    /// </para>
    /// <para>
    /// <b>本文件能证明什么</b>：语句被引擎接受，且重建之后索引<b>仍在且可用</b>
    /// （<c>IndexExists</c> 为 true）。它<b>不证明</b>「物理碎片被整理干净了」——
    /// 那要看页密度等统计，属于运维观测，不在本库的验证范围。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class RebuildIndexTests
    {
        private const string Table = "smoke_rebuild";
        private const string IndexName = "ix_smoke_rebuild_a";

        /// <summary>
        /// 重建索引：四家都要接受，MySQL 构建期拒绝。
        /// <para>
        /// 重建后再查一次 <c>IndexExists</c>：语句成功但索引没了（比如 PostgreSQL 的
        /// <c>REINDEX</c> 被写成 <c>DROP + CREATE</c> 的半截实现）会在这里红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 重建索引_引擎接受且索引仍在(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable<RebuildScratch>();
                    DdlIndex index = new DdlIndex { Name = IndexName };
                    index.Columns.Add(new DdlIndexColumn("a"));
                    db.Ddl.CreateIndex<RebuildScratch>(index);

                    if (engine == DbEngine.MySql)
                    {
                        WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.RebuildIndex<RebuildScratch>(IndexName); });
                        Assert.Equal("DDL.INDEX", ex.Feature);

                        // 拒绝之后索引必须还在（不是「先删后抛」）。
                        Assert.True(db.Schema.IndexExists<RebuildScratch>(IndexName));
                        return;
                    }

                    db.Ddl.RebuildIndex<RebuildScratch>(IndexName);
                    Assert.True(db.Schema.IndexExists<RebuildScratch>(IndexName));

                    // 重建后索引必须真的能用：写入 + 按索引列查，走不通会在这里暴露成读不到数据。
                    // 用 Ado 直发（列名按方言引用，Oracle 上是小写 "a"），避免把结论绑在 ORM 查询链上。
                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table);
                    string col = RealDbTargets.Quote(engine, "a");
                    db.Ado.ExecuteSql("INSERT INTO " + rel + " (" + col + ") VALUES (7)");
                    object count = db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM " + rel + " WHERE " + col + " = 7");
                    Assert.Equal(1, Convert.ToInt32(count));
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        /// <summary>
        /// 异步通道是另一份执行路径：只测同步的话，「异步那条忘了转方言」会静默通过。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步重建索引_与同步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable<RebuildScratch>();
                    DdlIndex index = new DdlIndex { Name = IndexName };
                    index.Columns.Add(new DdlIndexColumn("a"));
                    db.Ddl.CreateIndex<RebuildScratch>(index);

                    if (engine == DbEngine.MySql)
                    {
                        await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                            async delegate { await db.Ddl.RebuildIndexAsync<RebuildScratch>(IndexName); });
                        return;
                    }

                    await db.Ddl.RebuildIndexAsync<RebuildScratch>(IndexName);
                    Assert.True(db.Schema.IndexExists<RebuildScratch>(IndexName));
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        /// <summary>
        /// 重建<b>不存在的索引</b>必须报错 —— 这是「这两条语句真的在执行」的证据。
        /// <para>
        /// 如果实现退化成「静默什么都不做」，上面几条仍然全绿（索引本来就在）。
        /// 只有这条能证明语句真的发到了数据库。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 重建不存在的索引_必须报错(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable<RebuildScratch>();

                    if (engine == DbEngine.MySql)
                    {
                        // MySQL 在构建期就抛，与索引在不在无关。
                        Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.RebuildIndex<RebuildScratch>("ix_no_such_index"); }).Feature);
                        return;
                    }

                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ddl.RebuildIndex<RebuildScratch>("ix_no_such_index"); });
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        private static void Cleanup(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + RealDbTargets.TestSchema + "_" + Table + "\"';"
                    + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS "
                + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table));
        }
    }

    /// <summary>重建索引用实体（<see cref="RealDbTargets.TestSchema"/> 下的 smoke_rebuild）。</summary>
    [Table("smoke_rebuild", Schema = RealDbTargets.TestSchema)]
    public class RebuildScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "a")]
        public int A { get; set; }
    }
}
