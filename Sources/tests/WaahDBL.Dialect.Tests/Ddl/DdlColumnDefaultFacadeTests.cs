using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// 改 / 删默认值的<b>门面层</b>判据（D379）。
    /// <para>
    /// <b>为什么另开一个文件</b>：<see cref="DdlRenderingTests"/> 全部直连方言渲染器，
    /// 而「空表达式」「名字带点」「SQLite 能力位」这三条判据在 <c>DdlStatementBuilder</c> 里 ——
    /// 它们是<b>两个门面共用</b>的那一层，只测渲染器根本走不到。
    /// </para>
    /// <para>
    /// 这里一律走 <c>db.Ddl.Script</c>：只生成文本、不连库，所以不需要 ConnectionFactory，
    /// 但校验与 <c>db.Ddl</c> 完全同一份（D370 的收口）。
    /// </para>
    /// </summary>
    public class DdlColumnDefaultFacadeTests
    {
        /// <summary>
        /// 空表达式必须构建期拒：它要么渲染成语法错的 <c>SET DEFAULT</c>，
        /// 要么被整段跳过而<b>悄悄什么都没做</b>。删默认值有专门的出口。
        /// </summary>
        [Fact]
        public void 改列默认值_空表达式_四家构建期拒绝()
        {
            for (int i = 0; i < 4; i++)
            {
                using (WaahDBLContext db = CreateContext(i))
                {
                    Assert.Throws<ArgumentException>("defaultSql",
                        delegate { db.Ddl.Script.SetColumnDefault("t", "qty", null); });
                    Assert.Throws<ArgumentException>("defaultSql",
                        delegate { db.Ddl.Script.SetColumnDefault("t", "qty", ""); });
                    Assert.Throws<ArgumentException>("defaultSql",
                        delegate { db.Ddl.Script.SetColumnDefault("t", "qty", "   "); });
                }
            }
        }

        /// <summary>约束名是裸名：带点说明调用方写成了限定名，放行只会渲染出一个查不到的标识符。</summary>
        [Fact]
        public void 默认值约束名_带点或空白_四家构建期拒绝()
        {
            for (int i = 0; i < 4; i++)
            {
                using (WaahDBLContext db = CreateContext(i))
                {
                    Assert.Throws<ArgumentException>("constraintName",
                        delegate { db.Ddl.Script.SetColumnDefault("t", "qty", "0", "dbo.DF_t_qty"); });
                    Assert.Throws<ArgumentException>("constraintName",
                        delegate { db.Ddl.Script.SetColumnDefault("t", "qty", "0", "   "); });
                    Assert.Throws<ArgumentException>("constraintName",
                        delegate { db.Ddl.Script.DropColumnDefault("t", "qty", "dbo.DF_t_qty"); });
                }
            }
        }

        /// <summary>
        /// SQLite 在<b>能力位</b>上被拦（<c>SupportsAlterColumn = false</c>），
        /// 不是靠渲染器抛 —— 报文里必须出现能力位名，否则排查时找不到门禁在哪。
        /// </summary>
        [Fact]
        public void 改删默认值_SQLite_能力位构建期拒绝()
        {
            using (WaahDBLContext db = CreateContext(4))
            {
                Assert.Contains("SupportsAlterColumn",
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.Script.SetColumnDefault("t", "qty", "0"); }).Message);

                Assert.Contains("SupportsAlterColumn",
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.Script.DropColumnDefault("t", "qty"); }).Message);
            }
        }

        /// <summary>表名 / 列名为空同样在门面层被拒（与其余 DDL 出口同一判据）。</summary>
        [Fact]
        public void 改列默认值_表名或列名为空_构建期拒绝()
        {
            using (WaahDBLContext db = CreateContext(0))
            {
                Assert.Throws<ArgumentException>("table",
                    delegate { db.Ddl.Script.SetColumnDefault(null, "qty", "0"); });
                Assert.Throws<ArgumentException>("column",
                    delegate { db.Ddl.Script.SetColumnDefault("t", null, "0"); });
                Assert.Throws<ArgumentException>("column",
                    delegate { db.Ddl.Script.DropColumnDefault("t", null); });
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
    }
}
