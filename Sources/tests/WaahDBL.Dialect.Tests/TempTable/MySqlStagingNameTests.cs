using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using Xunit;

namespace WaahDBL.Dialect.Tests.TempTable
{
    /// <summary>
    /// <b>MySQL 的 staging 表名不能捏造一个不存在的库</b>（P43）。
    /// <para>
    /// <b>缺陷形态</b>：目标表没声明 schema 时，<c>NewStagingTableName</c> 回退成字面量 <c>"dbo"</c>
    /// —— 那是 <b>SQL Server</b> 的默认 schema，MySQL 里通常<b>根本没有这个库</b>。
    /// 于是批量 UPDATE / DELETE / Upsert 的 L3 路径在建 staging 时直接
    /// <c>Unknown database 'dbo'</c>：一个和用户代码毫无关系的字面量，报错还指不到根因。
    /// </para>
    /// <para>
    /// 现在的口径：<b>目标表带 schema 就跟它走</b>（本项目的约定是「一个 SQL Server schema
    /// = 一个 MySQL database」，连接串不设默认库）；<b>不带就用裸名</b>，
    /// 由 MySQL 的「会话当前库」语义决定 —— 连接串里有 <c>Database=…</c> 就能跑，
    /// 真的没有默认库时报的是驱动自己的 <c>No database selected</c>，
    /// 那句话<b>准确描述了缺什么</b>，而不是捏造一个从不存在的库。
    /// </para>
    /// </summary>
    public class MySqlStagingNameTests
    {
        private static string NewStagingName(string schema)
        {
            return ((IUpdateDeleteBulkDialect)new MySqlDialect()).NewStagingTableName(schema);
        }

        [Fact]
        public void 目标表无schema_不出现dbo()
        {
            string name = NewStagingName(null);

            Assert.DoesNotContain("dbo", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".", name);            // 裸名：交给会话当前库
            Assert.StartsWith("upd_staging_", name);
        }

        [Fact]
        public void 目标表有schema_跟着目标库走()
        {
            string name = NewStagingName("person");

            Assert.StartsWith("person.upd_staging_", name);
        }

        /// <summary>Upsert 的无参重载拿不到目标表 ⇒ 一定裸名（同样不许捏造 dbo）。</summary>
        [Fact]
        public void Upsert无参重载_也不出现dbo()
        {
            string name = ((IUpsertBulkDialect)new MySqlDialect()).NewStagingTableName();

            Assert.DoesNotContain("dbo", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".", name);
        }
    }
}
