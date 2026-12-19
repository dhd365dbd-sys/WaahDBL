using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>ToDictionary</c> 的同步版</b>（V90）。
    /// <para>
    /// 此前只有 <c>ToDictionaryAsync</c>，同步侧没有入口 —— 而 <see cref="ITerminal{T}"/> 开头的
    /// 设计原则写的是「<b>同步方法全部保留，异步为增量</b>」，这条恰好反了（只加了异步）。
    /// 属遗漏而非取舍：绝大多数调用方是同步的，被迫 <c>ToList().ToDictionary(…)</c> 自己写一遍，
    /// 而「重复键要抛」这条语义也就跟着每家各写一次。
    /// </para>
    /// <para>
    /// 语义与异步版逐条对应：<b>重复键抛</b>（走 <c>Dictionary.Add</c>，与 LINQ 一致，不静默覆盖）。
    /// </para>
    /// </summary>
    public class ToDictionarySyncTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static DataTable BuildTable(params int[] ids)
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("lot_no", typeof(string));
            table.Columns.Add("qty", typeof(decimal));
            table.Columns.Add("created_at", typeof(DateTime));
            table.Columns.Add("status", typeof(string));

            for (int i = 0; i < ids.Length; i++)
            {
                table.Rows.Add(ids[i], "L" + ids[i], 10m, new DateTime(2026, 1, 1), "New");
            }

            return table;
        }

        /// <summary>表链：按 <c>Id</c> 建字典，条数与键都对得上。</summary>
        [Fact]
        public void 表链_同步建字典()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable(1, 2, 3);

            using (WaahDBLContext db = CreateContext(connection))
            {
                Dictionary<int, OrderProbe> map = db.From<OrderProbe>("t").ToDictionary(o => o.Id);

                Assert.Equal(3, map.Count);
                Assert.Equal("L2", map[2].LotNo);
                Assert.Single(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>重复键必须抛</b>：这是本轮补入口时要一起钉住的语义 ——
        /// 若图省事写成 <c>dictionary[key] = item</c>，重复键会被<b>静默覆盖</b>，
        /// 「同一主键出现两次」这种数据问题就被吞掉了（与 LINQ 的 <c>ToDictionary</c> 不一致）。
        /// </summary>
        [Fact]
        public void 重复键_抛()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable(1, 1, 2);

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<ArgumentException>(
                    delegate { db.From<OrderProbe>("t").ToDictionary(o => o.Id); });
            }
        }

        /// <summary>投影链同构（它是另一份实现，不是同一段代码）。</summary>
        [Fact]
        public void 投影链_同步建字典()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable(1, 2);

            using (WaahDBLContext db = CreateContext(connection))
            {
                Dictionary<int, OrderProbe> map = db.From<OrderProbe>("t")
                    .Select(o => o)
                    .ToDictionary(o => o.Id);

                Assert.Equal(2, map.Count);
                Assert.Equal("L1", map[1].LotNo);
            }
        }

        /// <summary>
        /// <b>同步与异步等价</b>：同样的数据、同样的键选择器，两边给出的字典内容一致。
        /// <para>
        /// 这条防的是「同步版另写一套逻辑」（比如用 <c>dictionary[key] = item</c> 覆盖），
        /// 那样单独看每条测试都绿，两者却会给出不同结果。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 同步与异步结果一致()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable(1, 2, 3);

            using (WaahDBLContext db = CreateContext(connection))
            {
                Dictionary<int, OrderProbe> sync = db.From<OrderProbe>("t").ToDictionary(o => o.Id);

                connection.ReaderResult = BuildTable(1, 2, 3);
                Dictionary<int, OrderProbe> async = await db.From<OrderProbe>("t")
                    .ToDictionaryAsync(o => o.Id);

                Assert.Equal(sync.Count, async.Count);
                foreach (KeyValuePair<int, OrderProbe> pair in sync)
                {
                    Assert.True(async.ContainsKey(pair.Key));
                    Assert.Equal(pair.Value.LotNo, async[pair.Key].LotNo);
                }
            }
        }

        /// <summary>反向断言：空结果集给空字典（不抛）。</summary>
        [Fact]
        public void 空结果集_给空字典()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Dictionary<int, OrderProbe> map = db.From<OrderProbe>("t").ToDictionary(o => o.Id);
                Assert.Empty(map);
            }
        }
    }
}
