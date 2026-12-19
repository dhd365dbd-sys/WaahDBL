using System.Collections.Generic;
using System.Data;
using WaahDBL.Dialect;
using WaahDBL.Providers.Oracle;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.Oracle
{
    /// <summary>
    /// Oracle 方言**表面**测试（版本基线 19c）。
    /// <para>
    /// Oracle 的关键特征：参数前缀是<b>冒号</b>（五家中唯一）、双引号标识符但未加引号会折叠大写、
    /// <c>FETCH FIRST n ROWS ONLY</c> 分页、<b>无显式 BEGIN</b>（事务隐式开启）、
    /// 无 <c>RELEASE SAVEPOINT</c>。这些差异正是"参数前缀必须是数据位"的直接证据。
    /// </para>
    /// </summary>
    public class OracleDialectSurfaceTests
    {
        private static readonly OracleDialect Dialect = new OracleDialect();

        // ───────────────────────── 身份 ─────────────────────────

        [Fact]
        public void 方言名()
        {
            Assert.Equal("Oracle", Dialect.Name);
        }

        [Fact]
        public void 参数前缀_是冒号_五家中唯一()
        {
            // ⭐ 这一格是全项目"参数前缀做成数据位而非常量"的直接原因。
            Assert.Equal(":", Dialect.ParameterPrefix);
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
            // ⚠️ Oracle 未加引号会折叠为大写；加引号后大小写敏感。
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
        public void 只取N行_走FETCH_FIRST()
        {
            Assert.Equal(" FETCH FIRST 3 ROWS ONLY", Dialect.SelectPagination(3));
        }

        [Fact]
        public void 跳行加取行_走OFFSET_FETCH_NEXT()
        {
            Assert.Equal(" OFFSET 5 ROWS FETCH NEXT 3 ROWS ONLY", Dialect.SelectPagination(5, 3));
        }

        [Fact]
        public void 只取N行_零行()
        {
            Assert.Equal(" FETCH FIRST 0 ROWS ONLY", Dialect.SelectPagination(0));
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
            Assert.Equal(" ESCAPE '#'", Dialect.LikeEscapeClause('#'));
        }

        // ───────────────────────── 可选小接口 ─────────────────────────

        [Fact]
        public void 实现三个可选接口_无输出接口()
        {
            // Oracle 无 OUTPUT；RETURNING INTO 是 PL/SQL 取回绑定变量，
            // 直到 23c 才支持直接返回结果集 —— 基线 19c 内为 false。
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
        public void 语句级ForUpdate_别名加列名_用OF子句()
        {
            // ★ V52 A3：Oracle 的 OF 后必须跟**真实列名**（不能是列别名）——
            //   官方原文「the columns in the OF clause only indicate which table or view rows are locked.
            //   … However, you must specify an actual column name, not a column alias」，
            //   示例即 FOR UPDATE OF e.salary（e 是表别名）。
            Assert.Equal(
                " FOR UPDATE OF \"t\".\"Id\"",
                Dialect.RenderForUpdateClause(LockType.ForUpdate, Targets("t", "Id")));
        }

        [Fact]
        public void 语句级ForUpdate_无列名_退化为裸FOR_UPDATE()
        {
            // 列名缺失 = 单表链（唯一表时裸 FOR UPDATE 与 OF 等价）⇒ 退化成裸子句，不抛。
            Assert.Equal(" FOR UPDATE", Dialect.RenderForUpdateClause(LockType.ForUpdate, Targets("t")));
            Assert.Equal(" FOR UPDATE", Dialect.RenderForUpdateClause(LockType.ForUpdate, null));
        }

        [Fact]
        public void 语句级ForUpdate_多目标_一次拼接为单条OF()
        {
            // ★ V52 A2：此前逐别名各调一次 ⇒ 2 个别名产出「FOR UPDATE FOR UPDATE」（ORA-00933）。
            List<LockTarget> two = new List<LockTarget>(2);
            two.Add(new LockTarget("a", "Id"));
            two.Add(new LockTarget("b", "Code"));

            Assert.Equal(
                " FOR UPDATE OF \"a\".\"Id\", \"b\".\"Code\"",
                Dialect.RenderForUpdateClause(LockType.ForUpdate, two));
        }

        [Fact]
        public void 语句级ForUpdate_等待策略修饰()
        {
            Assert.Equal(
                " FOR UPDATE OF \"t\".\"Id\" NOWAIT",
                Dialect.RenderForUpdateClause(LockType.ForUpdateNoWait, Targets("t", "Id")));
            Assert.Equal(
                " FOR UPDATE OF \"t\".\"Id\" SKIP LOCKED",
                Dialect.RenderForUpdateClause(LockType.ForUpdateSkipLocked, Targets("t", "Id")));
        }

        // ───────────────────────── 事务翻译（ISavepointDialect）─────────────────────────
        // P22（Bug1 甲案）：原「BEGIN 无隔离级别时空串 / BEGIN 带隔离级别只发 SET TRANSACTION /
        // 脏读归入 READ COMMITTED」三条用例已删除 —— 「开事务 + 隔离级别」统一交给
        // DbConnection.BeginTransaction（ADO.NET 权威），方言侧不再有 TranslateBegin。
        // （Oracle 的 SET TRANSACTION 前缀本就是那条翻译的一部分。）


        // ★ P24：原「事务_COMMIT与ROLLBACK」用例已删除 ——
        //   TranslateCommit / TranslateRollback 从 ISavepointDialect 整体退役，
        //   事务的「开 / 交 / 滚」全部归 ADO.NET（见 ISavepointDialect 的类注释
        //   「生命周期收口史」，以及 12-TransactionRenderingTests 的 P24 反向断言）。

        [Fact]
        public void 事务_保存点全称写法()
        {
            Assert.Equal("SAVEPOINT sp1", Dialect.TranslateSavepoint("sp1"));
            Assert.Equal("ROLLBACK TO SAVEPOINT sp1", Dialect.TranslateRollbackToSavepoint("sp1"));
        }

        [Fact]
        public void 事务_释放保存点_是空串no_op()
        {
            // Oracle 的 SAVEPOINT 只能被 ROLLBACK TO 隐式释放，无显式 RELEASE 语法。
            Assert.Equal(string.Empty, Dialect.TranslateReleaseSavepoint("sp1"));
        }
    }
}
