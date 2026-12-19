using System.Collections.Generic;
using System.Data;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.MySql
{
    /// <summary>
    /// MySQL 方言**表面**测试（版本基线 8.0.19，D8）。
    /// <para>
    /// MySQL 的关键特征：反引号标识符（不受 ANSI_QUOTES 影响）、
    /// <c>LIMIT … OFFSET</c> 采用标准形态而非专有 <c>LIMIT n, m</c>、
    /// <c>\</c> 是默认转义符故 LIKE ESCAPE 须双写、<c>START TRANSACTION</c> 开启事务。
    /// </para>
    /// </summary>
    public class MySqlDialectSurfaceTests
    {
        private static readonly MySqlDialect Dialect = new MySqlDialect();

        // ───────────────────────── 身份 ─────────────────────────

        [Fact]
        public void 方言名()
        {
            Assert.Equal("MySql", Dialect.Name);
        }

        [Fact]
        public void 参数前缀_是_at()
        {
            Assert.Equal("@", Dialect.ParameterPrefix);
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 引用标识符_反引号()
        {
            Assert.Equal("`col`", Dialect.QuoteIdentifier("col"));
        }

        [Fact]
        public void 引用标识符_内部反引号翻倍()
        {
            Assert.Equal("`we``ird`", Dialect.QuoteIdentifier("we`ird"));
        }

        [Fact]
        public void 引用标识符_双引号原样保留()
        {
            // 反引号是 MySQL 的引用符，字符串里的 " 不需要任何转义。
            Assert.Equal("`a\"b`", Dialect.QuoteIdentifier("a\"b"));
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
        public void 跳行加取行_走标准LIMIT_OFFSET而非专有逗号形态()
        {
            // MySQL 专有的 LIMIT n, m 与 LIMIT m OFFSET n 等价，
            // 本项目统一用后者（便于与其他方言横向对照）。
            Assert.Equal(" LIMIT 3 OFFSET 5", Dialect.SelectPagination(5, 3));
            Assert.DoesNotContain(",", Dialect.SelectPagination(5, 3));
        }

        [Fact]
        public void 只取N行_零行()
        {
            Assert.Equal(" LIMIT 0", Dialect.SelectPagination(0));
        }

        // ───────────────────────── LIKE ESCAPE ─────────────────────────

        [Fact]
        public void LIKE转义_反斜杠必须双写()
        {
            // ⭐ MySQL 的 \ 本身是字符串字面量默认转义符，
            //    要表达"转义字符是反斜杠"必须写成 ESCAPE '\\'。
            Assert.Equal(" ESCAPE '\\\\'", Dialect.LikeEscapeClause('\\'));
        }

        [Fact]
        public void LIKE转义_任意字符都双写()
        {
            // 实现（MySqlDialect.LikeEscapeClause）是**无条件**双写，不区分字符是否反斜杠。
            // 注释里写明"escapeChar 恒为 '\'（翻译器统一）"，故这条路径实际只被 \ 走到；
            // 但断言按实现的实际行为钉死，避免日后误以为它做了条件判断。
            Assert.Equal(" ESCAPE '%%'", Dialect.LikeEscapeClause('%'));
            Assert.Equal(" ESCAPE '##'", Dialect.LikeEscapeClause('#'));
        }

        // ───────────────────────── 可选小接口 ─────────────────────────

        [Fact]
        public void 实现三个可选接口_无输出接口()
        {
            // MySQL 既无 OUTPUT 也无 RETURNING。
            Assert.IsAssignableFrom<IFunctionDialect>(Dialect);
            Assert.IsNotAssignableFrom<IOutputDialect>(Dialect);
            Assert.IsAssignableFrom<ILockDialect>(Dialect);
            Assert.IsAssignableFrom<ISavepointDialect>(Dialect);
        }

        // ───────────────────────── 锁提示（ILockDialect）─────────────────────────

        [Fact]
        public void 表级锁_一律空串()
        {
            Assert.Equal(string.Empty, Dialect.RenderTableLockHint(LockType.NoLock));
            Assert.Equal(string.Empty, Dialect.RenderTableLockHint(LockType.ForUpdate));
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
            Assert.Equal(" FOR UPDATE OF `t`", Dialect.RenderForUpdateClause(LockType.ForUpdate, Targets("t")));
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
            // ★ V52 A2：多目标必须拼成**一条**子句 —— 此前逐别名各调一次、每次返回完整子句。
            List<LockTarget> two = new List<LockTarget>(2);
            two.Add(new LockTarget("a", null));
            two.Add(new LockTarget("b", null));

            Assert.Equal(" FOR UPDATE OF `a`, `b`", Dialect.RenderForUpdateClause(LockType.ForUpdate, two));
        }

        [Fact]
        public void 语句级ForUpdate_等待策略修饰()
        {
            // ★ V51：需 MySQL 8.0+（5.7 无 NOWAIT / SKIP LOCKED）。
            Assert.Equal(" FOR UPDATE OF `t` NOWAIT", Dialect.RenderForUpdateClause(LockType.ForUpdateNoWait, Targets("t")));
            Assert.Equal(" FOR UPDATE OF `t` SKIP LOCKED", Dialect.RenderForUpdateClause(LockType.ForUpdateSkipLocked, Targets("t")));
        }

        // ───────────────────────── 事务翻译（ISavepointDialect）─────────────────────────

        // P22（Bug1 甲案）：原「BEGIN 用 START TRANSACTION / BEGIN 带隔离级别」两条用例已删除 ——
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
