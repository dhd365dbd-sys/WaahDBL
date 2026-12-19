using System;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D383：索引注释 —— 五引擎真库验证</b>。
    /// <para>
    /// 只两家兑现（PostgreSQL <c>COMMENT ON INDEX</c>、SQL Server 扩展属性），
    /// 三家构建期拒绝（Oracle <c>ORA-32594</c>、MySQL 只能在建索引时写、SQLite 无注释语法）。
    /// </para>
    /// <para>
    /// <b>每条用例都要「写进去 + 读回来」</b>：只断言「没抛异常」等于什么都没证明 ——
    /// 语句可以合法但挂到错的对象上（SQL Server 的 <c>class / minor_id</c> 组合就有这种风险）。
    /// 读回一律走引擎自己的目录，不走本库的读侧（读侧对索引注释还没有读取位置）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class IndexCommentTests
    {
        private const string Table = "smoke_ixcomment";
        private const string IndexName = "ix_smoke_ixcomment_a";
        private const string CommentText = "索引用途：按 a 查";

        /// <summary>
        /// 两家能写进去、能读回来；三家构建期拒绝且拒绝之后索引仍在。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 索引注释_写入并读回(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable<IndexCommentScratch>();
                    DdlIndex index = new DdlIndex { Name = IndexName };
                    index.Columns.Add(new DdlIndexColumn("a"));
                    db.Ddl.CreateIndex<IndexCommentScratch>(index);

                    if (engine == DbEngine.PostgreSql || engine == DbEngine.SqlServer)
                    {
                        db.Ddl.SetIndexComment<IndexCommentScratch>(IndexName, CommentText);
                        Assert.Equal(CommentText, ReadComment(engine, db));

                        // 清除后再读：PostgreSQL 是 IS NULL（目录里不留对象），
                        //   SQL Server 是设成空串（目录里留一行空值）。
                        //   两者在「有没有注释」这个问题上一致，所以都断言「空 / 无」。
                        db.Ddl.SetIndexComment<IndexCommentScratch>(IndexName, null);
                        string afterClear = ReadComment(engine, db);
                        Assert.True(string.IsNullOrEmpty(afterClear),
                            engine + " 清除注释后读回的不是空：" + (afterClear ?? "<null>"));
                        return;
                    }

                    string feature = engine == DbEngine.Sqlite ? "DDL.COMMENT" : "DDL.INDEX";
                    Assert.Equal(feature, Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.SetIndexComment<IndexCommentScratch>(IndexName, CommentText); }).Feature);

                    // 拒绝之后索引必须还在（不能是「先删了再抛」）。
                    Assert.True(db.Schema.IndexExists<IndexCommentScratch>(IndexName));
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        /// <summary>
        /// 注释能<b>覆盖</b>（不是只能写一次）。
        /// <para>
        /// SQL Server 走的是「先判存在再 update / add」：判据写错（少判 <c>class = 7</c> 或
        /// <c>minor_id</c>）时第二次会走 add 分支，报「属性已存在」—— 这条就会红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 索引注释_可覆盖(DbEngine engine)
        {
            if (engine != DbEngine.PostgreSql && engine != DbEngine.SqlServer)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable<IndexCommentScratch>();
                    DdlIndex index = new DdlIndex { Name = IndexName };
                    index.Columns.Add(new DdlIndexColumn("a"));
                    db.Ddl.CreateIndex<IndexCommentScratch>(index);

                    db.Ddl.SetIndexComment<IndexCommentScratch>(IndexName, "第一版");
                    Assert.Equal("第一版", ReadComment(engine, db));

                    db.Ddl.SetIndexComment<IndexCommentScratch>(IndexName, "第二版");
                    Assert.Equal("第二版", ReadComment(engine, db));
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        /// <summary>
        /// 单引号必须被转义：注释文本是<b>字面量</b>，不转义会被当成字符串结束符。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 索引注释_单引号转义(DbEngine engine)
        {
            if (engine != DbEngine.PostgreSql && engine != DbEngine.SqlServer)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable<IndexCommentScratch>();
                    DdlIndex index = new DdlIndex { Name = IndexName };
                    index.Columns.Add(new DdlIndexColumn("a"));
                    db.Ddl.CreateIndex<IndexCommentScratch>(index);

                    const string tricky = "it's a 'quoted' comment";
                    db.Ddl.SetIndexComment<IndexCommentScratch>(IndexName, tricky);
                    Assert.Equal(tricky, ReadComment(engine, db));
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        /// <summary>
        /// 从引擎目录读回索引注释。<b>只实现两家</b>（其余三家本来就不支持）。
        /// </summary>
        private static string ReadComment(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.PostgreSql)
            {
                // 必须按 schema 限定：不同 schema 可以有同名索引。
                object value = db.Ado.ExecuteScalar(
                    "SELECT obj_description(c.oid, 'pg_class') FROM pg_class c"
                    + " JOIN pg_namespace n ON n.oid = c.relnamespace"
                    + " WHERE c.relname = '" + IndexName + "' AND n.nspname = '"
                    + RealDbTargets.TestSchema + "'");
                return value == null || value == DBNull.Value ? null : Convert.ToString(value);
            }

            // SQL Server：扩展属性挂在 class = 7（索引）、minor_id = index_id 上。
            object ss = db.Ado.ExecuteScalar(
                "SELECT CAST(value AS NVARCHAR(400)) FROM sys.extended_properties"
                + " WHERE name = N'MS_Description' AND class = 7"
                + " AND major_id = OBJECT_ID(N'[" + RealDbTargets.TestSchema + "].[" + Table + "]')"
                + " AND minor_id = (SELECT index_id FROM sys.indexes"
                + " WHERE object_id = OBJECT_ID(N'[" + RealDbTargets.TestSchema + "].[" + Table + "]')"
                + " AND name = N'" + IndexName + "')");
            return ss == null || ss == DBNull.Value ? null : Convert.ToString(ss);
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

    /// <summary>索引注释用实体（<see cref="RealDbTargets.TestSchema"/> 下的 smoke_ixcomment）。</summary>
    [Table("smoke_ixcomment", Schema = RealDbTargets.TestSchema)]
    public class IndexCommentScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "a")]
        public int A { get; set; }
    }
}
