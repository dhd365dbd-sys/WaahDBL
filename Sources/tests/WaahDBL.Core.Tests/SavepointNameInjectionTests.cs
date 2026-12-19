using System;
using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>保存点名不能是 SQL 片段</b>（D304 / B12）。
    /// <para>
    /// <b>缺陷</b>：六个公开入口（<c>WaahDBLContext</c> 的 <c>SavePoint</c> / <c>RollbackToSavepoint</c> /
    /// <c>ReleaseSavepoint</c>，以及 <c>WaahDBLTransaction</c> 的同名三个）此前只校验
    /// <c>IsNullOrEmpty</c>，随后名字被<b>原样拼进 SQL</b>：
    /// 方言渲染成 <c>"SAVE TRAN " + name</c> / <c>"SAVEPOINT " + name</c>，
    /// 再由 <c>TransactionState.Execute</c> 整段交给 <c>CreateCommand(sql, null).ExecuteNonQuery()</c>。
    /// </para>
    /// <para>
    /// 于是 <c>db.SavePoint("x; DROP TABLE t; --")</c> 在 SQL Server / PostgreSQL / MySQL / SQLite 上
    /// 是<b>两条语句</b>（这四家的驱动都允许多语句），而且跑在事务内、通常是有写权限的账号上。
    /// </para>
    /// <para>
    /// <b>修法</b>：判据收在 <c>SavepointName.RequireValid</c> 一处（白名单 = 未引用标识符），
    /// 由 <c>WaahDBLTransaction</c> 的三个方法各调一次 —— <c>Context</c> 的三个只是转调，
    /// 所以六个入口全覆盖。**不加引号**：那会改变 Oracle 的标识符折叠语义，是行为变更。
    /// </para>
    /// </summary>
    public class SavepointNameInjectionTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>注入串：构建期否决，且一条 SQL 都不发</b>。
        /// <para>
        /// 判据落在 <c>SqlLog</c> 上：如果只是「抛了异常但先把 SQL 发了」，
        /// 真库上 DROP 已经执行了 —— 那时抛异常只是事后通知。
        /// </para>
        /// </summary>
        [Fact]
        public void SavePoint_注入串_构建期否决且不发SQL()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { tran.SavePoint("x; DROP TABLE t; --"); });

                    Assert.Equal("保存点名称", ex.Feature);
                    Assert.Contains("x; DROP TABLE t; --", ex.Message);   // 报文里有那个名字，便于定位
                    Assert.Contains("第 ", ex.Message);                   // 并报出是第几个字符（"第 2 个字符"）

                    // ★ 一条 SQL 都没发 —— 不是在注入之后才抛。
                    Assert.Empty(connection.SqlLog);
                }
            }
        }

        /// <summary>
        /// <b>三个动作共用同一判据</b>：回滚与释放同样不能成为注入入口。
        /// <para>
        /// 释放这一条尤其重要：SQL Server / Oracle 的 <c>TranslateReleaseSavepoint</c> 返回<b>空串</b>
        /// （no-op，不发 SQL），很容易把校验写进 <c>if (!string.IsNullOrEmpty(release))</c> 里面 ——
        /// 那样「换个方言就完全不校验」，同一份调用在两个库上行为不同。
        /// </para>
        /// </summary>
        [Fact]
        public void 三个动作都拦注入串_含no_op的释放()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { tran.RollbackToSavepoint("x; DROP TABLE t; --"); });

                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { tran.ReleaseSavepoint("x; DROP TABLE t; --"); });

                    Assert.Empty(connection.SqlLog);
                }
            }
        }

        /// <summary>
        /// <b>Context 的三个语法糖入口同样被拦</b>（它们是转调，不是另一份实现）。
        /// <para>
        /// 这条用例存在的理由：如果有人把校验写在 <c>WaahDBLTransaction</c> 里、而
        /// <c>WaahDBLContext</c> 将来改成自己拼 SQL，就只剩单据。
        /// </para>
        /// </summary>
        [Fact]
        public void Context语法糖入口_同样被拦()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.BeginTransaction();

                Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.SavePoint("x; DROP TABLE t; --"); });

                Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.RollbackToSavepoint("x; DROP TABLE t; --"); });

                Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.ReleaseSavepoint("x; DROP TABLE t; --"); });

                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>逐类非法字符都要拦</b>：空格、引号、括号、注释符、Unicode。
        /// <para>
        /// 这条不是"多测几个输入"，而是钉住<b>白名单</b>这个判据本身：
        /// 黑名单写法（拒绝 <c>;</c> 和 <c>--</c>）会漏掉 <c>'</c> / <c>"</c> / <c>/*</c> / 换行，
        /// 而白名单只要不是标识符字符就拒，天然没有漏网。
        /// </para>
        /// </summary>
        [Fact]
        public void 逐类非法字符_全部否决()
        {
            string[] illegal =
            {
                "sp 1",             // 空格
                "sp\t1",            // 制表符
                "sp\n1",            // 换行
                "sp'1",             // 单引号
                "sp\"1",            // 双引号
                "sp[1]",            // 方括号（SQL Server 的引用符）
                "sp`1",             // 反引号（MySQL 的引用符）
                "sp/*x*/",          // 块注释
                "1sp",              // 数字开头
                "$sp",              // $ 开头
                "保存点",            // Unicode
                "sp.1",             // 点号
                "sp-1"              // 连字符
            };

            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    for (int i = 0; i < illegal.Length; i++)
                    {
                        string name = illegal[i];

                        WaahDBL.NotSupportedException ex =
                            Assert.Throws<WaahDBL.NotSupportedException>(
                                delegate { tran.SavePoint(name); });

                        Assert.Equal("保存点名称", ex.Feature);

                        // ★ 含控制字符的名字，报文里给的是「（制表符）」「（换行符）」这种人能读的形式，
                        //   不原样输出 —— 否则日志里会出现看不见的字符，反而查不出来是哪个名字。
                        //   所以「原文出现在报文里」这条只对可见字符的名字成立。
                        if (name.IndexOfAny(new[] { '\t', '\n', '\r' }) < 0)
                        {
                            Assert.Contains(name, ex.Message);
                        }
                        else
                        {
                            Assert.Contains("第 ", ex.Message);
                        }
                    }

                    Assert.Empty(connection.SqlLog);
                }
            }
        }

        /// <summary>
        /// <b>超长名字否决</b>：上限 30（Oracle 未引用标识符 30 字节 / SQL Server 保存点名 32 字符）。
        /// <para>
        /// 不设上限的后果不是安全问题，而是<b>运行期才报错且指不出改法</b> ——
        /// 报错来自驱动，用户看到的是一句「标识符太长」。
        /// </para>
        /// </summary>
        [Fact]
        public void 超长名字_否决并给出上限()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    string tooLong = new string('a', 31);

                    WaahDBL.NotSupportedException ex =
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { tran.SavePoint(tooLong); });

                    Assert.Equal("保存点名称", ex.Feature);
                    Assert.Contains("30", ex.Message);
                    Assert.Empty(connection.SqlLog);
                }
            }
        }

        /// <summary>
        /// <b>合法名照常放行</b>（守卫生效的边界，防"一刀切"）。
        /// <para>
        /// 覆盖四类合法形态：纯小写、下划线开头、数字结尾、以及 <c>$</c> / <c>#</c>（Oracle / PG 允许）。
        /// 断言的是<b>渲染文本与改造前完全一致</b> —— 这正是选白名单而不是加引号的理由：
        /// 现有 SQL 一个字都不用变。
        /// </para>
        /// </summary>
        [Fact]
        public void 合法名_渲染文本与改造前一致()
        {
            string[] legal = { "after_order", "_tmp", "sp_1", "A$B#1", "SP2" };
            string[] expected =
            {
                "SAVEPOINT after_order",
                "SAVEPOINT _tmp",
                "SAVEPOINT sp_1",
                "SAVEPOINT A$B#1",
                "SAVEPOINT SP2"
            };

            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    for (int i = 0; i < legal.Length; i++)
                    {
                        tran.SavePoint(legal[i]);
                        Assert.Equal(expected[i], connection.SqlLog[i]);
                    }
                }
            }
        }

        /// <summary>
        /// <b>空值与空串保持原有的 <see cref="ArgumentNullException"/></b>。
        /// <para>
        /// 这是<b>既有公开契约</b>，不因为加了一道新守卫就改异常类型 ——
        /// 那会让调用方既有的 <c>catch (ArgumentNullException)</c> 失效（P-08：改一边没改对侧）。
        /// </para>
        /// </summary>
        [Fact]
        public void 空值与空串_仍是ArgumentNullException()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    Assert.Throws<ArgumentNullException>(delegate { tran.SavePoint(null); });
                    Assert.Throws<ArgumentNullException>(delegate { tran.SavePoint(string.Empty); });
                    Assert.Empty(connection.SqlLog);
                }
            }
        }
    }
}
