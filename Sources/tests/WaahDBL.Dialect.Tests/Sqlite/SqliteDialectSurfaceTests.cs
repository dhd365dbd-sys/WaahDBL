using System.Data;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Sqlite
{
    /// <summary>
    /// SQLite 方言**表面**测试：参数前缀、标识符引用、分页模板、LIKE ESCAPE、
    /// 可选小接口、事务翻译。
    /// <para>
    /// SQLite 的关键特征：参数前缀是 <c>@</c>（ADO.NET 命名参数，<b>不是</b> <c>?</c>）、
    /// 双引号标识符（ANSI 原生）、<c>LIMIT … OFFSET</c> 分页、
    /// <c>BEGIN</c> 不接受隔离级别（仅 Serializable）。
    /// </para>
    /// <para>
    /// ⚠️ 本文件存在的直接原因之一：曾有人误以为"SQLite 不支持 <c>@</c> 变量"。
    ///     事实上 <c>@</c> 是 SQLite 的 ADO.NET 参数写法（Microsoft.Data.Sqlite /
    ///     System.Data.SQLite 均受理），只有 <c>?</c>、<c>@</c>、<c>:</c>、<c>$</c> 四种前缀，
    ///     <c>@</c> 是其中合法的一种。此处把事实钉成断言，防止该误解再次传播。
    /// </para>
    /// </summary>
    public class SqliteDialectSurfaceTests
    {
        private static readonly SqliteDialect Dialect = new SqliteDialect();

        // ───────────────────────── 身份 ─────────────────────────

        [Fact]
        public void 方言名()
        {
            Assert.Equal("Sqlite", Dialect.Name);
        }

        [Fact]
        public void 参数前缀_是_at_不是问号()
        {
            // ⭐ SQLite 受理 ?/:/@/$ 四种前缀；本项目走 ADO.NET 命名参数，用 @。
            Assert.Equal("@", Dialect.ParameterPrefix);
            Assert.NotEqual("?", Dialect.ParameterPrefix);
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 引用标识符_ANSI双引号()
        {
            // SQLite 原生支持 ANSI 双引号标识符（[x] 与 `x` 是兼容层）。
            Assert.Equal("\"col\"", Dialect.QuoteIdentifier("col"));
        }

        [Fact]
        public void 引用标识符_内部双引号翻倍()
        {
            Assert.Equal("\"we\"\"ird\"", Dialect.QuoteIdentifier("we\"ird"));
        }

        [Fact]
        public void 引用标识符_方括号原样保留()
        {
            // [ 在 SQLite 里是兼容引用符，但作为标识符内容时不需要转义。
            Assert.Equal("\"a[b\"", Dialect.QuoteIdentifier("a[b"));
        }

        [Fact]
        public void 引用标识符_空串抛参数异常()
        {
            Assert.Throws<System.ArgumentException>(delegate { Dialect.QuoteIdentifier(""); });
        }

        [Fact]
        public void 引用标识符_null抛参数异常()
        {
            Assert.Throws<System.ArgumentException>(delegate { Dialect.QuoteIdentifier(null); });
        }

        // ───────────────────────── 分页模板 ─────────────────────────

        [Fact]
        public void 只取N行_走LIMIT()
        {
            Assert.Equal(" LIMIT 3", Dialect.SelectPagination(3));
        }

        [Fact]
        public void 跳行加取行_走LIMIT_OFFSET()
        {
            // SQLite 的 OFFSET 必须跟在 LIMIT 之后，不能单独出现。
            Assert.Equal(" LIMIT 3 OFFSET 5", Dialect.SelectPagination(5, 3));
        }

        [Fact]
        public void 只取N行_零行()
        {
            Assert.Equal(" LIMIT 0", Dialect.SelectPagination(0));
        }

        // ───────────────────────── LIKE ESCAPE ─────────────────────────

        [Fact]
        public void LIKE转义_反斜杠单写()
        {
            Assert.Equal(" ESCAPE '\\'", Dialect.LikeEscapeClause('\\'));
        }

        [Fact]
        public void LIKE转义_自定义字符()
        {
            Assert.Equal(" ESCAPE '!'", Dialect.LikeEscapeClause('!'));
        }

        // ───────────────────────── 可选小接口 ─────────────────────────

        [Fact]
        public void 实现三个可选接口_无锁接口()
        {
            // SQLite 无行级锁语法 → 不实现 ILockDialect。
            // 有 RETURNING（3.35.0+）→ 实现 IOutputDialect。
            Assert.IsAssignableFrom<IFunctionDialect>(Dialect);
            Assert.IsAssignableFrom<IOutputDialect>(Dialect);
            Assert.IsNotAssignableFrom<ILockDialect>(Dialect);
            Assert.IsAssignableFrom<ISavepointDialect>(Dialect);
        }

        // ───────────────────────── 事务翻译（ISavepointDialect）─────────────────────────

        // P22（Bug1 甲案）：原「BEGIN 隔离级别被忽略」用例已删除 ——
        // 「开事务」统一交给 DbConnection.BeginTransaction（ADO.NET 权威），
        // SQLite 此前两处都开，实测硬报错 `cannot start a transaction within a transaction`。


        // ★ P24：原「事务_COMMIT与ROLLBACK」用例已删除 ——
        //   TranslateCommit / TranslateRollback 从 ISavepointDialect 整体退役，
        //   事务的「开 / 交 / 滚」全部归 ADO.NET（见 ISavepointDialect 的类注释
        //   「生命周期收口史」，以及 12-TransactionRenderingTests 的 P24 反向断言）。

        [Fact]
        public void 事务_保存点省略SAVEPOINT关键字于释放与回滚()
        {
            // 建立时写全 SAVEPOINT，但 ROLLBACK TO / RELEASE 可省略该关键字（SQLite 语法）。
            Assert.Equal("SAVEPOINT sp1", Dialect.TranslateSavepoint("sp1"));
            Assert.Equal("ROLLBACK TO sp1", Dialect.TranslateRollbackToSavepoint("sp1"));
            Assert.Equal("RELEASE sp1", Dialect.TranslateReleaseSavepoint("sp1"));
        }
    }
}
