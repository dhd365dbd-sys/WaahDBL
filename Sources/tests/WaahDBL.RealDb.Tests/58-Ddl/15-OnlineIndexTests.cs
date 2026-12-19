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
    /// <b>D382：在线建索引 —— 五引擎真库验证</b>。
    /// <para>
    /// <b>本文件能证明什么、不能证明什么</b>（写清楚，免得被当成更强的证据）：
    /// </para>
    /// <list type="number">
    /// <item><b>能证明</b>：这四种完全不同的写法都被各自的引擎接受，并且真建出了
    /// <b>可用</b>的索引（<c>IndexExists</c> 为 true）。语法错、子句位置错、写法不被识别，
    /// 都会在这里红；</item>
    /// <item><b>不能证明</b>「建的时候真的没锁表」—— 那需要第二个会话在构建期间抢写，
    /// 属于并发时序测试，本文件不做。所以这里是<b>弱于</b>语义的验证，不冒充它。</item>
    /// </list>
    /// <para>
    /// 只碰 <c>waahdbltest.smoke_online</c>；入表前先幂等清理，finally 里删表。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OnlineIndexTests
    {
        private const string IndexName = "ix_smoke_online_a";

        /// <summary>
        /// 在线建索引：四家都要能建出来，SQLite 构建期拒绝。
        /// <para>
        /// <b>SQL Server 分版次</b>：<c>ONLINE = ON</c> 只有企业版 / 开发者版支持
        /// （<c>EngineEdition = 3</c>）。本库<b>不判版次</b>，所以标准版上必须由服务器拒掉 ——
        /// 这里就按实际版次分两条断言，反而把「本库不降级」这件事测到了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 在线建索引_引擎接受且建出可用索引(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<OnlineIndexScratch>();
                try
                {
                    DdlIndex index = OnlineIndex();

                    if (engine == DbEngine.Sqlite)
                    {
                        WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateIndex<OnlineIndexScratch>(index); });
                        Assert.Equal("DDL.INDEX", ex.Feature);
                        return;
                    }

                    if (engine == DbEngine.SqlServer && !SupportsOnlineIndex(db))
                    {
                        // 标准版 / Express：服务器报错，而**不能**留下半成品索引。
                        Assert.ThrowsAny<Exception>(
                            delegate { db.Ddl.CreateIndex<OnlineIndexScratch>(index); });
                        Assert.False(db.Schema.IndexExists<OnlineIndexScratch>(IndexName));
                        return;
                    }

                    db.Ddl.CreateIndex<OnlineIndexScratch>(index);
                    Assert.True(db.Schema.IndexExists<OnlineIndexScratch>(IndexName));

                    if (engine == DbEngine.PostgreSql)
                    {
                        // CONCURRENTLY 失败会留下 INVALID 索引（存在但不可用、不报错）。
                        // 成功路径也必须确认它是 valid —— 否则「建成了」这句话是假的。
                        object valid = db.Ado.ExecuteScalar(
                            "SELECT bool_and(i.indisvalid) FROM pg_index i"
                            + " JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = '" + IndexName + "'");
                        Assert.True(Convert.ToBoolean(valid));
                    }
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 幂等 + 在线：连做两次，第二次必须安静通过、索引仍在。
        /// <para>
        /// 这条专咬 PostgreSQL 的 <c>CREATE INDEX CONCURRENTLY IF NOT EXISTS</c> ——
        /// <c>CONCURRENTLY</c> 与 <c>IF NOT EXISTS</c> 的顺序写反是纯语法错误，
        /// 只有「幂等 + 在线」同时出现才会暴露。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 幂等在线建索引_第二次也安静(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<OnlineIndexScratch>();
                try
                {
                    DdlIndex index = OnlineIndex();

                    if (engine == DbEngine.Sqlite || engine == DbEngine.MySql)
                    {
                        // SQLite：在线建索引本身没有；MySQL：幂等建索引整体没有（D370）。
                        Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateIndexIfNotExists<OnlineIndexScratch>(index); }).Feature);
                        return;
                    }

                    if (engine == DbEngine.SqlServer && !SupportsOnlineIndex(db))
                    {
                        Assert.ThrowsAny<Exception>(
                            delegate { db.Ddl.CreateIndexIfNotExists<OnlineIndexScratch>(index); });
                        return;
                    }

                    db.Ddl.CreateIndexIfNotExists<OnlineIndexScratch>(index);
                    Assert.True(db.Schema.IndexExists<OnlineIndexScratch>(IndexName));

                    // 第二次：索引已存在，幂等出口必须什么都不做、也不报错。
                    db.Ddl.CreateIndexIfNotExists<OnlineIndexScratch>(index);
                    Assert.True(db.Schema.IndexExists<OnlineIndexScratch>(IndexName));
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 异步通道走的是另一份执行路径：只测同步的话，「异步那条没带 Online」会静默通过。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步在线建索引_与同步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<OnlineIndexScratch>();
                try
                {
                    DdlIndex index = OnlineIndex();

                    if (engine == DbEngine.Sqlite)
                    {
                        await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                            async delegate { await db.Ddl.CreateIndexAsync<OnlineIndexScratch>(index); });
                        return;
                    }

                    if (engine == DbEngine.SqlServer && !SupportsOnlineIndex(db))
                    {
                        await Assert.ThrowsAnyAsync<Exception>(
                            async delegate { await db.Ddl.CreateIndexAsync<OnlineIndexScratch>(index); });
                        return;
                    }

                    await db.Ddl.CreateIndexAsync<OnlineIndexScratch>(index);
                    Assert.True(db.Schema.IndexExists<OnlineIndexScratch>(IndexName));
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 夹具 ─────────────────────────

        private static DdlIndex OnlineIndex()
        {
            DdlIndex index = new DdlIndex { Name = IndexName, Online = true };
            index.Columns.Add(new DdlIndexColumn { Name = "a" });
            return index;
        }

        /// <summary>
        /// SQL Server 的 <c>ONLINE = ON</c> 只对企业版 / 开发者版可用（<c>EngineEdition = 3</c>）。
        /// 其余版次（Standard = 2、Express = 4）上服务器必须报错。
        /// </summary>
        private static bool SupportsOnlineIndex(WaahDBLContext db)
        {
            int edition = Convert.ToInt32(
                db.Ado.ExecuteScalar("SELECT CAST(SERVERPROPERTY('EngineEdition') AS int)"));
            return edition == 3;
        }

        private static void DropIfExists(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                DropOracleTable(db, RealDbTargets.TestSchema + "_smoke_online");
                DropOracleTable(db, "smoke_online");
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS "
                    + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_smoke_online"));
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, "smoke_online"));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS "
                + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, "smoke_online"));
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, "smoke_online"));
        }

        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\"';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }

    /// <summary>在线建索引专用实体（<see cref="RealDbTargets.TestSchema"/> 下的 smoke_online）。</summary>
    [Table("smoke_online", Schema = RealDbTargets.TestSchema)]
    public class OnlineIndexScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "a")]
        public int A { get; set; }
    }
}
