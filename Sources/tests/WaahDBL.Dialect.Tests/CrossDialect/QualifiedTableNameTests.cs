using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>「schema + 表名」的限定名渲染 —— 全库唯一一处实现</b>（P47 / P49）。
    /// <para>
    /// <b>为什么单独钉它</b>：这段逻辑此前在 <b>7 处</b>各写一遍（三个渲染器的表引用、三个方言的
    /// TRUNCATE / BulkInsert 目标名、Oracle 的 <c>RenderQualifiedTarget</c>），加上核心层
    /// <c>UpsertBuilder</c> 的临时表通道一份。其中 <c>BulkInsert</c> 那份把 <c>schema + "." + table</c>
    /// <b>整体</b>加引号（<c>"APP.Orders"</c> ⇒ Oracle 当成一个表名 ⇒ <c>ORA-00942</c>，P47）；
    /// 核心层那份<b>根本不看折叠开关</b>（P49）。现在统一到
    /// <see cref="QualifiedTableName.Render"/>，这里把**两种形状 × 五种方言**逐一钉死。
    /// </para>
    /// <para>
    /// 判据只查「两段各加引用符」与「单标识符」两个形态，不查整条语句 —— 语句由各自的 Golden 测试负责。
    /// </para>
    /// </summary>
    public class QualifiedTableNameTests
    {
        private const string Schema = "app";
        private const string Table = "orders";

        /// <summary>
        /// 不折叠：<b>两段各加引用符</b>（引号里的点不是限定符）。
        /// <para>这是 P47 的核心判据：<c>"app"."orders"</c> ≠ <c>"app.orders"</c>。</para>
        /// </summary>
        [Fact]
        public void 不折叠_两段各加引用符()
        {
            Assert.Equal("\"app\".\"orders\"", QualifiedTableName.Render(new OracleDialect(), Schema, Table));
            Assert.Equal("`app`.`orders`", QualifiedTableName.Render(new MySqlDialect(), Schema, Table));
            Assert.Equal("\"app\".\"orders\"", QualifiedTableName.Render(new SqliteDialect(), Schema, Table));
            Assert.Equal("[app].[orders]", QualifiedTableName.Render(new SqlServerDialect(), Schema, Table));
            Assert.Equal("\"app\".\"orders\"", QualifiedTableName.Render(new PostgreSqlDialect(), Schema, Table));
        }

        /// <summary>折叠：<c>schema_table</c> <b>一个</b>标识符（中间是下划线，不是点）。</summary>
        [Fact]
        public void 折叠_单标识符()
        {
            Assert.Equal(
                "\"app_orders\"",
                QualifiedTableName.Render(new OracleDialect { CollapseSchemaIntoTablename = true }, Schema, Table));

            Assert.Equal(
                "`app_orders`",
                QualifiedTableName.Render(new MySqlDialect { CollapseSchemaIntoTablename = true }, Schema, Table));

            Assert.Equal(
                "\"app_orders\"",
                QualifiedTableName.Render(new SqliteDialect { CollapseSchemaIntoTablename = true }, Schema, Table));
        }

        /// <summary>
        /// 两个模式对同一方言必须给出<b>不同</b>文本 —— 抓「开关根本没接上」。
        /// <para>
        /// 只断言两种形态各自正确还不够：如果一个方言的实现无视开关（永远折叠或永远不折叠），
        /// 上面两条里必有一条会红 —— 但那种红会指向"形态写错了"，而真正的原因是"开关没接"。
        /// 这条把责任说清楚。
        /// </para>
        /// </summary>
        [Fact]
        public void 三个折叠方言_开关必须起作用()
        {
            Assert.NotEqual(
                QualifiedTableName.Render(new OracleDialect(), Schema, Table),
                QualifiedTableName.Render(new OracleDialect { CollapseSchemaIntoTablename = true }, Schema, Table));

            Assert.NotEqual(
                QualifiedTableName.Render(new MySqlDialect(), Schema, Table),
                QualifiedTableName.Render(new MySqlDialect { CollapseSchemaIntoTablename = true }, Schema, Table));

            Assert.NotEqual(
                QualifiedTableName.Render(new SqliteDialect(), Schema, Table),
                QualifiedTableName.Render(new SqliteDialect { CollapseSchemaIntoTablename = true }, Schema, Table));
        }

        /// <summary>
        /// 没有 schema 时一律裸名（<c>null</c> 与空串等价）——
        /// 折叠分支此时若参与，会拼出 <c>"_orders"</c> 这种带前导下划线的名字（表不存在）。
        /// </summary>
        [Fact]
        public void 没有schema_裸名_且折叠不参与()
        {
            IDialect[] dialects = new IDialect[]
            {
                new OracleDialect { CollapseSchemaIntoTablename = true },
                new MySqlDialect { CollapseSchemaIntoTablename = true },
                new SqliteDialect { CollapseSchemaIntoTablename = true }
            };

            for (int i = 0; i < dialects.Length; i++)
            {
                IDialect dialect = dialects[i];
                string expected = dialect.QuoteIdentifier(Table);

                Assert.Equal(expected, QualifiedTableName.Render(dialect, null, Table));
                Assert.Equal(expected, QualifiedTableName.Render(dialect, string.Empty, Table));
            }
        }

        /// <summary>方言为 <c>null</c> 时立刻抛（不要静默返回一个裸表名）。</summary>
        [Fact]
        public void 方言为空_抛()
        {
            Assert.Throws<ArgumentNullException>(
                delegate { QualifiedTableName.Render(null, Schema, Table); });
        }
    }
}
