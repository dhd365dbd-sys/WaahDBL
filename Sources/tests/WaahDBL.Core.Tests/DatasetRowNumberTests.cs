using System;
using System.Data;
using System.Data.Common;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>Ado.UpdateDataset</c> 的报错行号必须是「原始行号」</b>（P37）。
    /// <para>
    /// <b>缺陷形态</b>：报错行号用的是 <c>table.Rows.IndexOf(row) + 1</c>，而
    /// <c>row.AcceptChanges()</c> 会把<b>已成功处理的 Deleted 行从 Rows 里移除</b>
    /// —— 于是后续行的下标整体前移，报出来的行号<b>比真实行号小 1</b>。
    /// 遍历本身早就用快照避开了这个陷阱（<c>Deleting</c> 会少删一行），只有报错行号没跟上。
    /// </para>
    /// <para>
    /// ★ 实测校正：<c>DataRowCollection.IndexOf</c> 对 <b>Deleted</b> 行返回的是它当前的位置
    /// （不是 -1，-1 只出现在 <b>Detached</b> 之后）。所以症状是「错位 1」而不是「第 0 行」。
    /// </para>
    /// </summary>
    public class DatasetRowNumberTests
    {
        private static WaahDBLContext Create(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static DataTable BuildTable(out DataRow deleted, out DataRow modified)
        {
            DataTable table = new DataTable("t");
            table.Columns.Add("id", typeof(int));
            table.Rows.Add(1);
            table.Rows.Add(2);
            table.AcceptChanges();   // 先落成 Unchanged，避免 Added 抢先把 insertCommand 用掉

            deleted = table.Rows[0];
            modified = table.Rows[1];

            deleted.Delete();                 // 第 1 行：Deleted，会被成功处理并移除
            modified["id"] = 20;              // 第 2 行：Modified，这里故意不给 updateCommand

            return table;
        }

        /// <summary>
        /// <b>Deleted 行被接受并移除后，下一行的行号仍是原始行号</b>（应为「第 2 行」）。
        /// <para>
        /// 旧实现会报「第 1 行」（移除后 <c>IndexOf</c> 从 1 变成 0）—— 指向了另一行数据。
        /// </para>
        /// </summary>
        [Fact]
        public void 移除已删除行后_报错行号仍是原始行号()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = Create(connection))
            {
                DataRow deleted;
                DataRow modified;
                DataTable table = BuildTable(out deleted, out modified);

                DataSet set = new DataSet();
                set.Tables.Add(table);

                using (DbCommand deleteCommand = connection.CreateCommand())
                {
                    deleteCommand.CommandText = "DELETE FROM t WHERE id = 1";

                    InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                        delegate
                        {
                            // 只有 deleteCommand：Deleted 行成功 → 被移除；然后 Modified 行缺 updateCommand。
                            db.Ado.UpdateDataset(null, deleteCommand, null, set, "t");
                        });

                    Assert.Contains("第 2 行", ex.Message);
                    Assert.DoesNotContain("第 1 行", ex.Message);
                }

                // Deleted 行确实被写掉了（证明「成功 → 移除」这一步真的发生了，用例没空转）。
                Assert.Equal(1, table.Rows.Count);
            }
        }
    }
}
