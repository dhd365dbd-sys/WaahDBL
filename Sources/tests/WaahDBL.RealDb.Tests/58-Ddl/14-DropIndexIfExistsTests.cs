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
    /// <b>D380：五引擎幂等删索引真库验证</b>。
    /// <para>
    /// <b>为什么必须跑真库</b>：这四家的「不存在也不报错」是四种完全不同的机制 ——
    /// 原生 <c>IF EXISTS</c>（PG / SQLite）、<c>sys.indexes</c> 条件块（SQL Server）、
    /// 匿名块 <c>EXECUTE IMMEDIATE + SQLCODE = -1418</c>（Oracle）。
    /// 渲染对不等于跑得通：Oracle 的错误码写错会变成「索引存在时不删、不存在时反而抛」，
    /// SQL Server 的 <c>OBJECT_ID</c> 解析在折叠 / 带 schema 两种形态下都可能是 NULL。
    /// </para>
    /// <para>
    /// 只碰 <c>waahdbltest.smoke_ixidem</c>（Oracle / SQLite 折叠为 <c>waahdbltest_smoke_ixidem</c>）；
    /// 入表前先幂等清理，finally 里删表。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DropIndexIfExistsTests
    {
        private const string TableName = "smoke_ixidem";
        private const string IndexName = "ix_smoke_ixidem_name";

        /// <summary>
        /// 索引<b>从来不存在</b>时连删两次：两次都得跑完，既不报错也不做别的事。
        /// <para>
        /// 这是幂等的核心承诺 ——「可重复执行的部署脚本」第二次跑必须安静通过。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 幂等删索引_索引不存在时也不报错(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<IndexIdemScratch>();
                try
                {
                    if (engine == DbEngine.MySql)
                    {
                        // MySQL 没有 DROP INDEX IF EXISTS，也没有匿名块 ⇒ 构建期否决。
                        WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.DropIndexIfExists<IndexIdemScratch>(IndexName); });
                        Assert.Equal("DDL.INDEX", ex.Feature);
                        return;
                    }

                    db.Ddl.DropIndexIfExists<IndexIdemScratch>(IndexName);
                    db.Ddl.DropIndexIfExists<IndexIdemScratch>(IndexName);
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 索引<b>真存在</b>时删得掉：删前 <c>IndexExists</c> 为 true、删后 false，再删一次仍不报错。
        /// <para>
        /// <b>为什么删后用目录查而不是「再删一次」</b>：再删一次在幂等语句上永远成功，
        /// 不能证明第一次真的删了。目录查询才是独立证据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 幂等删索引_索引存在时真的删掉(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<IndexIdemScratch>();
                try
                {
                    DdlIndex index = new DdlIndex();
                    index.Name = IndexName;
                    index.Columns.Add(new DdlIndexColumn { Name = "name" });
                    db.Ddl.CreateIndex<IndexIdemScratch>(index);

                    Assert.True(db.Schema.IndexExists<IndexIdemScratch>(IndexName));

                    if (engine == DbEngine.MySql)
                    {
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.DropIndexIfExists<IndexIdemScratch>(IndexName); });

                        // 幂等出口被拒，但索引仍在（不是「抛了但偷偷删掉」）。
                        Assert.True(db.Schema.IndexExists<IndexIdemScratch>(IndexName));
                        return;
                    }

                    db.Ddl.DropIndexIfExists<IndexIdemScratch>(IndexName);
                    Assert.False(db.Schema.IndexExists<IndexIdemScratch>(IndexName));

                    // 已删之后再来一次：幂等出口的全部意义所在。
                    db.Ddl.DropIndexIfExists<IndexIdemScratch>(IndexName);
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>异步路径必须与同步等价（D270 的教训：同步修了、异步没修）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 幂等删索引_异步与同步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<IndexIdemScratch>();
                try
                {
                    DdlIndex index = new DdlIndex();
                    index.Name = IndexName;
                    index.Columns.Add(new DdlIndexColumn { Name = "name" });

                    if (engine == DbEngine.MySql)
                    {
                        await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                            async delegate { await db.Ddl.DropIndexIfExistsAsync<IndexIdemScratch>(IndexName); });
                        return;
                    }

                    db.Ddl.CreateIndex<IndexIdemScratch>(index);
                    await db.Ddl.DropIndexIfExistsAsync<IndexIdemScratch>(IndexName);
                    Assert.False(db.Schema.IndexExists<IndexIdemScratch>(IndexName));

                    // 异步幂等：不存在时也不报错。
                    await db.Ddl.DropIndexIfExistsAsync<IndexIdemScratch>(IndexName);
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 清理：折叠名与裸名各删一次，本身失败不抛（与 05-IdempotentDdlTests 同口径）。
        /// </summary>
        private static void DropIfExists(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                DropOracleTable(db, RealDbTargets.TestSchema + "_" + TableName);
                DropOracleTable(db, TableName);
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + TableName));
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
        }

        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            // 加引号 + 原样小写：本库的 DDL 都走 QuoteIdentifier，Oracle 因此保留了小写对象名。
            // 错误码 942（表不存在）之外的错误必须原样抛 —— 这也是被测匿名块本身的判据。
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\"';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }

    /// <summary>幂等删索引专用实体（与 <see cref="RealDbTargets.TestSchema"/> 下的 smoke_ixidem 对应）。</summary>
    [Table("smoke_ixidem", Schema = RealDbTargets.TestSchema)]
    public class IndexIdemScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }
}
