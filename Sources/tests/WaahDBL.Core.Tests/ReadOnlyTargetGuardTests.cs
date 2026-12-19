using System;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>只读视图不得作 DML 目标</b>（B54 / D328）。
    /// <para>
    /// <c>[Table(ReadOnly = true)]</c> 承诺「一切 DML 在构建期抛」（V15 §4.3），
    /// 但此前 <c>TableInfo.ReadOnly</c> <b>只有定义、没有消费点</b>：5 个 DML 入口全都
    /// 直接 <c>MetadataCache.Get</c> 就开干，SQL 照常发出去。
    /// </para>
    /// <para>
    /// <b>为什么每条都要断言「一条 SQL 都没发」</b>：构建期否决的意义就在这里 ——
    /// 只断言抛异常不够（渲染期也可能抛）。<c>connection.SqlLog</c> 为空才是真守住。
    /// </para>
    /// </summary>
    public class ReadOnlyTargetGuardTests
    {
        private static WaahDBLContext CreateContext(out FakeConnection connection)
        {
            FakeConnection local = new FakeConnection();

            System.Data.DataTable table = new System.Data.DataTable();
            table.Columns.Add("Id", typeof(int));
            local.ReaderResult = table;
            local.NonQueryResult = 1;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return local; };

            connection = local;
            return new WaahDBLContext(options);
        }

        /// <summary><c>INSERT</c> 到只读视图 ⇒ 构建期抛，且<b>零 SQL</b>。</summary>
        [Fact]
        public void 只读视图_Insert_构建期抛()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.InsertInto<ReadOnlyProbe>().Values(new ReadOnlyProbe { Id = 1 }).Execute();
                });

                Assert.Contains("ReadOnly", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary><c>UPDATE</c> 到只读视图 ⇒ 构建期抛，且<b>零 SQL</b>。</summary>
        [Fact]
        public void 只读视图_Update_构建期抛()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<ReadOnlyProbe>().Set(p => p.Id, 2).Where(p => p.Id == 1).Execute();
                });

                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary><c>DELETE</c> 到只读视图 ⇒ 构建期抛，且<b>零 SQL</b>。</summary>
        [Fact]
        public void 只读视图_Delete_构建期抛()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.Delete<ReadOnlyProbe>().Where(p => p.Id == 1).Execute();
                });

                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <c>TRUNCATE</c> 到只读视图 ⇒ 构建期抛。
        /// <para>这条最要紧：TRUNCATE 是 DDL，MySQL / Oracle 上会<b>隐式提交用户的事务</b>。</para>
        /// </summary>
        [Fact]
        public void 只读视图_Truncate_构建期抛()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.Truncate<ReadOnlyProbe>();
                });

                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary><c>UPSERT</c> 到只读视图 ⇒ 构建期抛。</summary>
        [Fact]
        public void 只读视图_Upsert_构建期抛()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.Upsert<ReadOnlyProbe>()
                        .Values(new ReadOnlyProbe { Id = 1 })
                        .Execute();
                });

                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>对照：可写实体不受影响</b> —— 防「一刀切」。
        /// </summary>
        [Fact]
        public void 可写实体_Insert_正常执行()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                db.InsertInto<OrderProbe>().Values(new OrderProbe { Id = 1 }).Execute();

                Assert.NotEmpty(connection.SqlLog);
            }
        }
    }
}
