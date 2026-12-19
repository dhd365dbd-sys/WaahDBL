using System.Collections.Generic;
using System.Data;
using WaahDBL.Dialect;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.PostgreSql
{
    /// <summary>
    /// PostgreSQL 方言**表面**测试：参数前缀、标识符引用、分页模板、LIKE ESCAPE、
    /// 可选小接口、事务翻译、锁提示。
    /// <para>
    /// PG 的关键特征：ANSI 双引号标识符（且未加引号会折叠小写）、
    /// <c>LIMIT … OFFSET</c> 分页、`FOR UPDATE OF 列` 形态的语句级锁。
    /// </para>
    /// </summary>
    public class PostgreSqlDialectSurfaceTests
    {
        private static readonly PostgreSqlDialect Dialect = new PostgreSqlDialect();

        // ───────────────────────── 身份 ─────────────────────────

        [Fact]
        public void 方言名()
        {
            Assert.Equal("PostgreSql", Dialect.Name);
        }

        [Fact]
        public void 参数前缀_是_at()
        {
            Assert.Equal("@", Dialect.ParameterPrefix);
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 引用标识符_ANSI双引号()
        {
            Assert.Equal("\"col\"", Dialect.QuoteIdentifier("col"));
        }

        [Fact]
        public void 引用标识符_大小写原样保留()
        {
            // ⚠️ PG 未加引号的标识符折叠为小写；加引号后大小写敏感。
            // "恒等、不猜约定"要求原样透传。
            Assert.Equal("\"LotNo\"", Dialect.QuoteIdentifier("LotNo"));
        }

        [Fact]
        public void 引用标识符_内部双引号翻倍()
        {
            Assert.Equal("\"we\"\"ird\"", Dialect.QuoteIdentifier("we\"ird"));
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
            // PG 的 \ 是 LIKE 的默认转义符，但显式 ESCAPE 时单写即可。
            Assert.Equal(" ESCAPE '\\'", Dialect.LikeEscapeClause('\\'));
        }

        [Fact]
        public void LIKE转义_波浪号()
        {
            Assert.Equal(" ESCAPE '~'", Dialect.LikeEscapeClause('~'));
        }

        // ───────────────────────── 可选小接口 ─────────────────────────

        [Fact]
        public void 实现四个可选接口_无输出接口()
        {
            // PG 无 SQL Server 式 OUTPUT；它有 RETURNING —— 由 IOutputDialect 承接。
            Assert.IsAssignableFrom<IFunctionDialect>(Dialect);
            Assert.IsAssignableFrom<IOutputDialect>(Dialect);
            Assert.IsAssignableFrom<ILockDialect>(Dialect);
            Assert.IsAssignableFrom<ISavepointDialect>(Dialect);
        }

        // ───────────────────────── 锁提示（ILockDialect）─────────────────────────

        [Fact]
        public void 表级锁_一律空串()
        {
            // PG 无表级锁提示语法；NOLOCK 语义靠 MVCC 默认不阻塞读。
            Assert.Equal(string.Empty, Dialect.RenderTableLockHint(LockType.NoLock));
            Assert.Equal(string.Empty, Dialect.RenderTableLockHint(LockType.ForUpdate));
            Assert.Equal(string.Empty, Dialect.RenderTableLockHint(LockType.ForUpdateNoWait));
            Assert.Equal(string.Empty, Dialect.RenderTableLockHint(LockType.ForUpdateSkipLocked));
        }

        /// <summary>构造单目标锁列表（V52 A3：别名 + 可选列名）。</summary>
        private static IList<LockTarget> Targets(string alias)
        {
            List<LockTarget> list = new List<LockTarget>(1);
            list.Add(new LockTarget(alias, null));
            return list;
        }

        private static IList<LockTarget> Targets(string alias, string column)
        {
            List<LockTarget> list = new List<LockTarget>(1);
            list.Add(new LockTarget(alias, column));
            return list;
        }

        [Fact]
        public void 语句级ForUpdate_带别名_用OF子句()
        {
            Assert.Equal(" FOR UPDATE OF \"t\"", Dialect.RenderForUpdateClause(LockType.ForUpdate, Targets("t")));
        }

        [Fact]
        public void 语句级ForUpdate_无别名_裸FOR_UPDATE()
        {
            Assert.Equal(" FOR UPDATE", Dialect.RenderForUpdateClause(LockType.ForUpdate, null));
            Assert.Equal(" FOR UPDATE", Dialect.RenderForUpdateClause(LockType.ForUpdate, Targets("")));
        }

        [Fact]
        public void 语句级ForUpdate_多目标_一次拼接为单条OF()
        {
            // ★ V52 A2：PG 的 OF 取**表别名**（与 Oracle 需要列名不同），多目标拼成一条。
            List<LockTarget> two = new List<LockTarget>(2);
            two.Add(new LockTarget("a", null));
            two.Add(new LockTarget("b", null));

            Assert.Equal(" FOR UPDATE OF \"a\", \"b\"", Dialect.RenderForUpdateClause(LockType.ForUpdate, two));
        }

        [Fact]
        public void 语句级ForUpdate_等待策略修饰()
        {
            // ⭐ V51：等待策略是值名的一部分，落在 FOR UPDATE [OF 别名] 之后。
            Assert.Equal(" FOR UPDATE OF \"t\" NOWAIT", Dialect.RenderForUpdateClause(LockType.ForUpdateNoWait, Targets("t")));
            Assert.Equal(" FOR UPDATE OF \"t\" SKIP LOCKED", Dialect.RenderForUpdateClause(LockType.ForUpdateSkipLocked, Targets("t")));
            Assert.Equal(" FOR UPDATE NOWAIT", Dialect.RenderForUpdateClause(LockType.ForUpdateNoWait, null));
            Assert.Equal(" FOR UPDATE SKIP LOCKED", Dialect.RenderForUpdateClause(LockType.ForUpdateSkipLocked, null));
        }

        // ───────────────────────── 事务翻译（ISavepointDialect）─────────────────────────
        // P22（Bug1 甲案）：原「BEGIN 不带隔离级别 / BEGIN 带隔离级别」两条用例已删除 ——
        // 「开事务 + 隔离级别」统一交给 DbConnection.BeginTransaction（ADO.NET 权威）。


        // ★ P24：原「事务_COMMIT与ROLLBACK」用例已删除 ——
        //   TranslateCommit / TranslateRollback 从 ISavepointDialect 整体退役，
        //   事务的「开 / 交 / 滚」全部归 ADO.NET（见 ISavepointDialect 的类注释
        //   「生命周期收口史」，以及 12-TransactionRenderingTests 的 P24 反向断言）。

        [Fact]
        public void 事务_保存点全称写法()
        {
            Assert.Equal("SAVEPOINT sp1", Dialect.TranslateSavepoint("sp1"));
            Assert.Equal("ROLLBACK TO SAVEPOINT sp1", Dialect.TranslateRollbackToSavepoint("sp1"));
            Assert.Equal("RELEASE SAVEPOINT sp1", Dialect.TranslateReleaseSavepoint("sp1"));
        }
    }
}
