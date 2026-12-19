using System.Collections.Generic;
using System.Data;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.SqlServer;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.SqlServer
{
    /// <summary>
    /// SQL Server 方言**表面**测试：参数前缀、标识符引用、分页模板、LIKE ESCAPE、
    /// 可选小接口实现与否、事务翻译、锁提示。
    /// <para>
    /// 与 <c>CrossDialect\CapabilityMatrixTests</c> 的分工：那里管"能力标志 19 格"，
    /// 这里管"标志之外的方言表面"——即 <see cref="IDialect"/> 上的纯函数成员。
    /// 两者合起来才是一份方言的完整契约。
    /// </para>
    /// <para>
    /// 本文件是**单库归档**：一个方言自己的全部表面断言放一个文件夹，改动时一眼能看到影响面。
    /// </para>
    /// </summary>
    public class SqlServerDialectSurfaceTests
    {
        private static readonly SqlServerDialect Dialect = new SqlServerDialect();

        // ───────────────────────── 身份 ─────────────────────────

        [Fact]
        public void 方言名()
        {
            Assert.Equal("SqlServer", Dialect.Name);
        }

        [Fact]
        public void 参数前缀_是_at()
        {
            Assert.Equal("@", Dialect.ParameterPrefix);
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 引用标识符_方括号包裹()
        {
            Assert.Equal("[col]", Dialect.QuoteIdentifier("col"));
        }

        [Fact]
        public void 引用标识符_内部右方括号翻倍()
        {
            // SQL Server 的转义规则：] → ]]
            Assert.Equal("[we]]ird]", Dialect.QuoteIdentifier("we]ird"));
        }

        [Fact]
        public void 引用标识符_内部左方括号不转义()
        {
            // 只有 ] 是需转义的字符，[ 原样保留。
            Assert.Equal("[a[b]", Dialect.QuoteIdentifier("a[b"));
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
        public void 只取N行_走OFFSET_FETCH()
        {
            // ⚠️ SQL Server 无后缀式 TOP，借用 OFFSET 0 ROWS FETCH NEXT n。
            Assert.Equal(" OFFSET 0 ROWS FETCH NEXT 3 ROWS ONLY", Dialect.SelectPagination(3));
        }

        [Fact]
        public void 跳行加取行_走OFFSET_FETCH()
        {
            Assert.Equal(" OFFSET 5 ROWS FETCH NEXT 3 ROWS ONLY", Dialect.SelectPagination(5, 3));
        }

        [Fact]
        public void 只取N行_零行()
        {
            Assert.Equal(" OFFSET 0 ROWS FETCH NEXT 0 ROWS ONLY", Dialect.SelectPagination(0));
        }

        // ───────────────────────── LIKE ESCAPE ─────────────────────────

        [Fact]
        public void LIKE转义_反斜杠单写()
        {
            // SQL Server 的 \ 不是默认转义符，单写即可（对比 MySQL 的双写）。
            Assert.Equal(" ESCAPE '\\'", Dialect.LikeEscapeClause('\\'));
        }

        [Fact]
        public void LIKE转义_百分号()
        {
            Assert.Equal(" ESCAPE '%'", Dialect.LikeEscapeClause('%'));
        }

        // ───────────────────────── 可选小接口 ─────────────────────────

        [Fact]
        public void 实现全部四个可选接口()
        {
            // SQL Server 是五家里实现面最广的：函数 + 输出 + 锁 + 保存点。
            Assert.IsAssignableFrom<IFunctionDialect>(Dialect);
            Assert.IsAssignableFrom<IOutputDialect>(Dialect);
            Assert.IsAssignableFrom<ILockDialect>(Dialect);
            Assert.IsAssignableFrom<ISavepointDialect>(Dialect);
        }

        // ───────────────────────── 锁提示（ILockDialect）─────────────────────────

        [Fact]
        public void 表级锁_NOlOCK提示()
        {
            // ⭐ 唯一原生支持 NOLOCK 的方言。
            Assert.Equal(" WITH (NOLOCK)", Dialect.RenderTableLockHint(LockType.NoLock));
        }

        [Fact]
        public void 表级锁_ForUpdate族_不含HOLDLOCK()
        {
            // ⭐ V51：删 HOLDLOCK —— 它「equivalent to SERIALIZABLE」会附带键范围锁，
            //    而 PG 的 FOR UPDATE 不锁范围 ⇒ 过严 ≠ 等价。
            Assert.Equal(" WITH (UPDLOCK, ROWLOCK)", Dialect.RenderTableLockHint(LockType.ForUpdate));
            Assert.Equal(" WITH (UPDLOCK, ROWLOCK, NOWAIT)", Dialect.RenderTableLockHint(LockType.ForUpdateNoWait));
            Assert.Equal(" WITH (UPDLOCK, ROWLOCK, READPAST)", Dialect.RenderTableLockHint(LockType.ForUpdateSkipLocked));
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
        public void 语句级ForUpdate_空串()
        {
            // SQL Server 的 ForUpdate 族已在表级表达，无语句级子句（含三种等待策略）。
            Assert.Equal(string.Empty, Dialect.RenderForUpdateClause(LockType.ForUpdate, Targets("t")));
            Assert.Equal(string.Empty, Dialect.RenderForUpdateClause(LockType.ForUpdateNoWait, Targets("t")));
            Assert.Equal(string.Empty, Dialect.RenderForUpdateClause(LockType.ForUpdateSkipLocked, Targets("t")));
        }

        // ───────────────────────── 事务翻译（ISavepointDialect）─────────────────────────
        // P22（Bug1 甲案）：原「BEGIN / BEGIN 带隔离级别 / BEGIN 隔离级别快照」三条用例已删除 ——
        // 「开事务 + 隔离级别」统一交给 DbConnection.BeginTransaction（ADO.NET 权威），
        // 方言侧不再有 TranslateBegin（此前两处都开 = Bug1 双开）。

        // ★ P24：原「事务_COMMIT与ROLLBACK带TRAN后缀」用例已删除 ——
        //   TranslateCommit / TranslateRollback 从 ISavepointDialect 整体退役，
        //   事务的「开 / 交 / 滚」全部归 ADO.NET（见 ISavepointDialect 的类注释「生命周期收口史」，
        //   以及 12-TransactionRenderingTests 里的 P24 反向断言）。

        [Fact]
        public void 事务_保存点用SAVE_TRAN关键字()
        {
            // SQL Server 关键字是 SAVE TRAN 而非 SAVEPOINT。
            Assert.Equal("SAVE TRAN sp1", Dialect.TranslateSavepoint("sp1"));
        }

        [Fact]
        public void 事务_回滚到保存点_用ROLLBACK_TRAN()
        {
            Assert.Equal("ROLLBACK TRAN sp1", Dialect.TranslateRollbackToSavepoint("sp1"));
        }

        [Fact]
        public void 事务_释放保存点_是空串no_op()
        {
            // 无 RELEASE SAVEPOINT 语法；标记点持续到 COMMIT/ROLLBACK。
            Assert.Equal(string.Empty, Dialect.TranslateReleaseSavepoint("sp1"));
        }

        // ───────────────── UPSERT 临时表建表（D308） ─────────────────

        private static ColumnInfo Column(string name)
        {
            return ColumnInfo.ForProjection(
                typeof(StagingProbe).GetProperty(name));
        }

        private sealed class StagingProbe
        {
            public string LotNo { get; set; }

            public int Seq { get; set; }
        }

        /// <summary>
        /// <b>建 staging 表只复制插入列，不用 <c>*</c></b>（D308）。
        /// <para>
        /// 真库已复现：<c>SELECT TOP 0 * INTO</c> 会把「不在插入列里、NOT NULL、靠 DEFAULT」的列
        /// 也搬进 staging，而 <c>SELECT INTO</c> <b>不复制 DEFAULT 约束</b> ⇒
        /// 灌数报 <c>Cannot insert the value NULL into column 'status'</c>，
        /// 而同样数据走多行 VALUES 路径成功。
        /// </para>
        /// <para>
        /// ★ 这条离线用例的价值：真库那条只能在 SQL Server 上跑，
        /// 而「建表文本用的是列清单还是 <c>*</c>」是纯字符串事实 —— 任何机器上都能钉住。
        /// </para>
        /// </summary>
        [Fact]
        public void Upsert临时表_建表只复制插入列()
        {
            List<ColumnInfo> columns = new List<ColumnInfo>();
            columns.Add(Column("LotNo"));
            columns.Add(Column("Seq"));

            string ddl = Dialect.RenderCreateStagingTable("[dbo].[t]", "#stg", columns);

            Assert.Equal("SELECT TOP 0 [LotNo], [Seq] INTO [#stg] FROM [dbo].[t]", ddl);

            // ★ 关键断言：不能出现 `*` —— 那正是把无关的 NOT NULL 列搬进来、
            //   然后因为「SELECT INTO 不复制 DEFAULT」而灌数失败的成因。
            Assert.DoesNotContain("*", ddl);
        }

        /// <summary>
        /// <b>列清单为空时回退 <c>*</c></b>（防御）：正常路径不会走到，
        /// 但如果将来有人传 null，宁可退化成「复制全表」也不要拼出一条非法 SQL。
        /// </summary>
        [Fact]
        public void Upsert临时表_列为空时回退星号()
        {
            string ddl = Dialect.RenderCreateStagingTable("[dbo].[t]", "#stg", null);

            Assert.Equal("SELECT TOP 0 * INTO [#stg] FROM [dbo].[t]", ddl);
        }
    }
}
