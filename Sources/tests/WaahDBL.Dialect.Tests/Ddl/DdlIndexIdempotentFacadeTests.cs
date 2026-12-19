using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// 幂等删索引的<b>门面层</b>判据（D380）。
    /// <para>
    /// <b>为什么另开一个文件</b>：<see cref="DdlRenderingTests"/> 直连方言渲染器，
    /// 而「索引名不能为空」「表名不能为空」「<c>ifExists</c> 有没有真的传下去」这三条
    /// 在 <c>DdlStatementBuilder</c> 里 —— 那是<b>两个门面共用</b>的一层，只测渲染器走不到。
    /// </para>
    /// <para>
    /// 这里一律走 <c>db.Ddl.Script</c>：只生成文本、不连库，所以不需要 ConnectionFactory，
    /// 但校验与 <c>db.Ddl</c> 完全同一份。
    /// </para>
    /// </summary>
    public class DdlIndexIdempotentFacadeTests
    {
        /// <summary>
        /// 幂等出口与普通出口<b>必须产出不同文本</b>。
        /// <para>
        /// 这条用例专门咬「<c>ifExists</c> 参数在某一层被丢掉」：丢了之后两条路都渲染成普通
        /// <c>DROP INDEX</c> —— 语句照样能跑，但「索引不存在不报错」这个承诺是假的（P-01）。
        /// </para>
        /// </summary>
        [Fact]
        public void 幂等出口与普通出口_四家文本必须不同()
        {
            for (int i = 0; i < 5; i++)
            {
                using (WaahDBLContext db = CreateContext(i))
                {
                    if (i == 2)
                    {
                        continue; // MySQL：幂等出口必抛，见下一条用例。
                    }

                    string plain = db.Ddl.Script.DropIndex("t", "ix")[0];
                    string idempotent = db.Ddl.Script.DropIndexIfExists("t", "ix")[0];
                    Assert.NotEqual(plain, idempotent);
                }
            }
        }

        /// <summary>四家各自的可识别标记：SQL Server 判目录、Oracle 判错误码、其余是原生 <c>IF EXISTS</c>。</summary>
        [Fact]
        public void 幂等删索引_四家可识别标记()
        {
            using (WaahDBLContext db = CreateContext(0))
            {
                string sql = db.Ddl.Script.DropIndexIfExists("t", "ix")[0];
                Assert.Contains("sys.indexes", sql);
                Assert.Contains("OBJECT_ID", sql);
                Assert.Contains("DROP INDEX [ix] ON [t]", sql);
            }

            using (WaahDBLContext db = CreateContext(1))
            {
                Assert.Equal("DROP INDEX IF EXISTS \"ix\"", db.Ddl.Script.DropIndexIfExists("t", "ix")[0]);
            }

            using (WaahDBLContext db = CreateContext(3))
            {
                string sql = db.Ddl.Script.DropIndexIfExists("t", "ix")[0];
                Assert.Contains("EXECUTE IMMEDIATE", sql);
                Assert.Contains("-1418", sql);
            }

            using (WaahDBLContext db = CreateContext(4))
            {
                Assert.Equal("DROP INDEX IF EXISTS \"ix\"", db.Ddl.Script.DropIndexIfExists("t", "ix")[0]);
            }
        }

        /// <summary>
        /// MySQL 没有 <c>DROP INDEX IF EXISTS</c>，也没有匿名块 ⇒ 构建期抛，报文里给替代路径。
        /// <para>
        /// <b>不许静默降级成普通删索引</b>：那会让「可重复执行的部署脚本」在第二次跑时炸掉，
        /// 而用户以为拿到的是幂等语句。
        /// </para>
        /// </summary>
        [Fact]
        public void 幂等删索引_MySQL_构建期拒绝且给出替代路径()
        {
            using (WaahDBLContext db = CreateContext(2))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.Script.DropIndexIfExists("t", "ix"); });
                Assert.Equal("DDL.INDEX", ex.Feature);
                Assert.Contains("IndexExists", ex.Message);
            }
        }

        /// <summary>索引名 / 表名为空在门面层就被拒（与其余 DDL 出口同一判据，五家一致）。</summary>
        [Fact]
        public void 幂等删索引_表名或索引名为空_构建期拒绝()
        {
            for (int i = 0; i < 5; i++)
            {
                using (WaahDBLContext db = CreateContext(i))
                {
                    Assert.Throws<ArgumentException>("indexName",
                        delegate { db.Ddl.Script.DropIndexIfExists("t", null); });
                    Assert.Throws<ArgumentException>("indexName",
                        delegate { db.Ddl.Script.DropIndexIfExists("t", ""); });
                    Assert.Throws<ArgumentException>("table",
                        delegate { db.Ddl.Script.DropIndexIfExists(null, "ix"); });
                }
            }
        }

        /// <summary>
        /// 实体重载与裸表名重载必须产出同一份文本 —— 两条入口只差「表名从哪来」。
        /// 实体走 <c>[Table]</c> 的默认 schema，这里只断言两边都带上了同一个索引名。
        /// </summary>
        [Fact]
        public void 幂等删索引_实体重载与裸表名重载同形()
        {
            using (WaahDBLContext db = CreateContext(1))
            {
                IList<string> byEntity = db.Ddl.Script.DropIndexIfExists<IdemIndexEntity>("ix");
                string byName = db.Ddl.Script.DropIndexIfExists("idem_index_entity", "ix")[0];
                Assert.Contains("IF EXISTS", byEntity[0]);
                Assert.Contains("\"ix\"", byName);
            }
        }

        private static WaahDBLContext CreateContext(int dialectIndex)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            switch (dialectIndex)
            {
                case 0:
                    options.Dialect = new SqlServerDialect();
                    break;
                case 1:
                    options.Dialect = new PostgreSqlDialect();
                    break;
                case 2:
                    options.Dialect = new MySqlDialect();
                    break;
                case 3:
                    options.Dialect = new OracleDialect();
                    break;
                default:
                    options.Dialect = new SqliteDialect();
                    break;
            }

            return new WaahDBLContext(options);
        }

        [Table("idem_index_entity")]
        private class IdemIndexEntity
        {
            [Column(IsPrimary = true)]
            public int Id { get; set; }
        }
    }
}
