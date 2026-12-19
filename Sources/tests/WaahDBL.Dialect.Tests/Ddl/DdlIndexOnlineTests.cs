using System;
using System.Collections.Generic;
using WaahDBL.Ddl;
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
    /// <b>D382：在线建索引</b>。同一个语义四种语法，都必须按完整 SQL 文本咬住：
    /// SQL Server <c>WITH (ONLINE = ON)</c>、PostgreSQL <c>INDEX CONCURRENTLY</c>、
    /// MySQL <c>ALGORITHM=INPLACE LOCK=NONE</c>、Oracle <c>ONLINE</c>；
    /// SQLite 没有这个概念 ⇒ 构建期抛。
    /// <para>
    /// <b>为什么每一家都要单独断言位置</b>：这四个子句在各自语法里的位置完全不同 ——
    /// SQL Server 在最末尾（<c>INCLUDE</c> / <c>WHERE</c> 之后）、PostgreSQL 在
    /// <c>INDEX</c> 与 <c>IF NOT EXISTS</c> 之间、MySQL 在列清单之后、Oracle 也在末尾。
    /// 放错位置时四家都只会报「语法错误」，报文指不出是哪个关键字放错了。
    /// </para>
    /// <para>
    /// 列序与能力矩阵一致：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite。
    /// </para>
    /// </summary>
    public class DdlIndexOnlineTests
    {
        // ───────────────────────── 基本形态 ─────────────────────────

        /// <summary>
        /// 在线建索引：四家黄金文本，SQLite 构建期拒绝。
        /// <para>
        /// SQLite 不是「写法不同」，是<b>没有这件事</b>：单写者本地库，没有并发 DML 需要让路。
        /// 静默忽略等于给调用方一个无法验证的承诺。
        /// </para>
        /// </summary>
        [Fact]
        public void 在线建索引_四家黄金文本_SQLite构建期拒绝()
        {
            DdlIndex index = OnlineIndex();

            Assert.Equal("CREATE INDEX [ix] ON [t] ([a]) WITH (ONLINE = ON)",
                new SqlServerDialect().RenderCreateIndex(null, "t", index));
            Assert.Equal("CREATE INDEX CONCURRENTLY \"ix\" ON \"t\" (\"a\")",
                new PostgreSqlDialect().RenderCreateIndex(null, "t", index));
            Assert.Equal("CREATE INDEX `ix` ON `t` (`a`) ALGORITHM=INPLACE LOCK=NONE",
                new MySqlDialect().RenderCreateIndex(null, "t", index));
            Assert.Equal("CREATE INDEX \"ix\" ON \"t\" (\"a\") ONLINE",
                new OracleDialect().RenderCreateIndex(null, "t", index));

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderCreateIndex(null, "t", index); });
            Assert.Equal("DDL.INDEX", ex.Feature);
        }

        /// <summary>
        /// <c>Online = false</c> 时<b>一个字都不能多</b>。
        /// <para>
        /// 这条咬的是「子句无条件追加」：把 <c>ONLINE</c> / <c>CONCURRENTLY</c> /
        /// <c>ALGORITHM</c> 写死在拼装里，普通建索引就会变成在线建 ——
        /// 语句照样成功，只是生产环境上多锁了一次表（或反过来，多占了一份并发资源）。
        /// </para>
        /// </summary>
        [Fact]
        public void 离线建索引_不出现任何在线子句()
        {
            DdlIndex index = new DdlIndex { Name = "ix" };
            index.Columns.Add(new DdlIndexColumn("a"));

            string[] texts = new string[]
            {
                new SqlServerDialect().RenderCreateIndex(null, "t", index),
                new PostgreSqlDialect().RenderCreateIndex(null, "t", index),
                new MySqlDialect().RenderCreateIndex(null, "t", index),
                new OracleDialect().RenderCreateIndex(null, "t", index),
                new SqliteDialect().RenderCreateIndex(null, "t", index)
            };

            for (int i = 0; i < texts.Length; i++)
            {
                Assert.DoesNotContain("ONLINE", texts[i]);
                Assert.DoesNotContain("CONCURRENTLY", texts[i]);
                Assert.DoesNotContain("ALGORITHM", texts[i]);
                Assert.DoesNotContain("LOCK", texts[i]);
            }
        }

        // ───────────────────────── 与其他子句共存 ─────────────────────────

        /// <summary>
        /// PostgreSQL：<c>CONCURRENTLY</c> 必须在 <c>IF NOT EXISTS</c> <b>之前</b>，
        /// 且与 <c>UNIQUE</c> / <c>INCLUDE</c> / <c>WHERE</c> 共存。
        /// <para>
        /// 顺序写反（<c>INDEX IF NOT EXISTS CONCURRENTLY</c>）是纯语法错误 ——
        /// 而这种错只有在「幂等 + 在线」同时出现时才暴露，单独测任一项都测不到。
        /// </para>
        /// </summary>
        [Fact]
        public void 在线建索引_PostgreSQL与幂等唯一覆盖筛选四合一()
        {
            DdlIndex index = FullIndex();

            Assert.Equal(
                "CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS \"ix\" ON \"t\" (\"a\")"
                + " INCLUDE (\"b\") WHERE a > 0",
                new PostgreSqlDialect().RenderCreateIndexIfNotExists(null, "t", index));
        }

        /// <summary>
        /// SQL Server：<c>WITH (ONLINE = ON)</c> 必须排在 <c>INCLUDE</c> 与 <c>WHERE</c> <b>之后</b>。
        /// <para>
        /// 这里断言的是<b>位置</b>而不是「包含」：<c>WITH</c> 写在 <c>WHERE</c> 前面同样是
        /// 语法错误，但 <c>Contains</c> 会照样通过 —— 那正是「测了但没咬住」。
        /// </para>
        /// </summary>
        [Fact]
        public void 在线建索引_SQLServer的WITH排在INCLUDE与WHERE之后()
        {
            DdlIndex index = FullIndex();

            string sql = new SqlServerDialect().RenderCreateIndex(null, "t", index);

            Assert.EndsWith(" INCLUDE ([b]) WHERE a > 0 WITH (ONLINE = ON)", sql);
            Assert.True(sql.IndexOf("WITH (ONLINE = ON)") > sql.IndexOf("WHERE a > 0"));
            Assert.True(sql.IndexOf("WITH (ONLINE = ON)") > sql.IndexOf("INCLUDE"));
        }

        /// <summary>
        /// Oracle：<c>ONLINE</c> 属于 <c>index_attributes</c>，排在列清单之后，与 <c>UNIQUE</c> 共存。
        /// </summary>
        [Fact]
        public void 在线建索引_Oracle的ONLINE在列清单之后()
        {
            DdlIndex index = new DdlIndex { Name = "ix", IsUnique = true, Online = true };
            index.Columns.Add(new DdlIndexColumn("a"));

            Assert.Equal("CREATE UNIQUE INDEX \"ix\" ON \"t\" (\"a\") ONLINE",
                new OracleDialect().RenderCreateIndex(null, "t", index));
        }

        // ───────────────────────── 其他出口 ─────────────────────────

        /// <summary>
        /// 幂等出口不能绕过在线判定：SQLite 两条出口都抛。
        /// <para>
        /// 两个出口各判一次最容易漏一处（P-01）。SQLite 的判定写在
        /// <c>RenderCreateIndexCore</c> 里，两条出口共用，这里把两条都走一遍。
        /// </para>
        /// </summary>
        [Fact]
        public void 在线建索引_SQLite两条出口都拒绝()
        {
            DdlIndex index = OnlineIndex();

            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderCreateIndexIfNotExists(null, "t", index); }).Feature);

            // MySQL 的幂等建索引整体被否决（D370），与 Online 无关 —— 确认否决仍先发生。
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateIndexIfNotExists(null, "t", index); }).Feature);
        }

        /// <summary>
        /// MySQL 的<b>两个建表出口</b>对 <c>Online</c> 的处理必须一致且说得清。
        /// <para>
        /// 普通建表把索引作为独立 <c>CREATE INDEX</c> 发 ⇒ 能带 <c>ALGORITHM</c> / <c>LOCK</c>；
        /// 幂等建表把索引<b>内联</b>成 <c>KEY</c> 子句 ⇒ 那两个子句没有位置。
        /// 如果内联出口静默忽略，同一个 <see cref="DdlIndex"/> 走不同出口会得到
        /// 「在线」与「离线」两种行为 —— 所以内联出口必须抛。
        /// </para>
        /// </summary>
        [Fact]
        public void 在线建索引_MySQL普通建表带ALGORITHM_幂等内联出口拒绝()
        {
            DdlTable table = IndexedTable();

            // 普通建表把索引作为<b>独立语句</b>发（末尾那几条），不是内联 KEY。
            IList<string> statements = new MySqlDialect().RenderCreateTable(table);
            string createIndex = statements[statements.Count - 1];
            Assert.Contains("CREATE INDEX", createIndex);
            Assert.Contains("ALGORITHM=INPLACE LOCK=NONE", createIndex);

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateTableIfNotExists(table); });
            Assert.Equal("DDL.INDEX", ex.Feature);
            Assert.Contains("ALGORITHM", ex.Message);
        }

        // ───────────────────────── 夹具 ─────────────────────────

        private static DdlIndex OnlineIndex()
        {
            DdlIndex index = new DdlIndex { Name = "ix", Online = true };
            index.Columns.Add(new DdlIndexColumn("a"));
            return index;
        }

        private static DdlIndex FullIndex()
        {
            DdlIndex index = new DdlIndex
            {
                Name = "ix",
                IsUnique = true,
                Online = true,
                Filter = "a > 0"
            };
            index.Columns.Add(new DdlIndexColumn("a"));
            index.IncludeColumns.Add("b");
            return index;
        }

        private static DdlTable IndexedTable()
        {
            DdlTable table = new DdlTable { Name = "t" };
            table.Columns.Add(new DdlColumn
            {
                Name = "id",
                ClrType = typeof(int),
                IsPrimary = true,
                IsNullable = false
            });
            table.Columns.Add(new DdlColumn
            {
                Name = "a",
                ClrType = typeof(int),
                IsNullable = true
            });
            table.Indexes.Add(OnlineIndex());
            return table;
        }
    }
}
