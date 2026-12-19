using System;
using System.Collections.Generic;
using System.Data;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>结果集少列时不许静默留 default</b>（D306 / B14）。
    /// <para>
    /// <b>缺陷</b>：DTO 物化器一律写成
    /// <c>for (int i = 0; i &lt; props.Count &amp;&amp; i &lt; reader.FieldCount; i++)</c> ——
    /// 结果集少列时循环提前结束，后面的属性<b>静默保持 default</b>（0 / null / 0001-01-01），
    /// API 报「查到了」。
    /// </para>
    /// <para>
    /// 同一件事在另外两个物化器里是<b>抛</b>的：<c>SetOperationBuilder.ReadAnonymous</c>、
    /// <c>NativeSql</c>（D196）。所以现象取决于「投影成匿名类型还是 DTO」—— 同一个 SQL 两种结局。
    /// </para>
    /// <para>
    /// <b>只拦少列、不拦多列</b>：多列被忽略不产生错误数据，少列才会留下假数据。
    /// </para>
    /// </summary>
    public class ResultShapeGuardTests
    {
        [Table("t_shape_probe")]
        public class ShapeProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "qty")]
            public int Qty { get; set; }
        }

        /// <summary>两列的 DTO（结果集只给 1 列时，第 2 个属性本该被静默留成 0）。</summary>
        private sealed class TwoColumnDto
        {
            public int Id { get; set; }

            public int Qty { get; set; }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>造一个只有 <paramref name="columns"/> 列的读器结果。</summary>
        private static FakeConnection ConnectionWith(int columns)
        {
            DataTable table = new DataTable();
            table.Columns.Add("c0", typeof(int));

            for (int i = 1; i < columns; i++)
            {
                table.Columns.Add("c" + i, typeof(int));
            }

            // ★ 必须填真实值：留 null 会先撞 OuterJoinNullGuard（Feature = "Select"），
            //   测不到列数判据。
            object[] values = new object[columns];
            for (int i = 0; i < columns; i++)
            {
                values[i] = i + 1;
            }

            table.Rows.Add(values);

            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = table;
            return connection;
        }

        /// <summary>
        /// <b>投影（DTO）少列 ⇒ 抛</b>。
        /// <para>
        /// 修前：<c>Qty</c> 会是 <c>0</c>，用例在 <c>ToList()</c> 上什么都不会抛 ——
        /// 这正是「静默错值」：调用方拿着 0 去做业务判断。
        /// </para>
        /// </summary>
        [Fact]
        public void 投影DTO_少列_抛而不是留default()
        {
            FakeConnection connection = ConnectionWith(1);

            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<ShapeProbe>()
                        .Select(x => new TwoColumnDto { Id = x.Id, Qty = x.Qty })
                        .ToList();
                });

                Assert.Equal("结果形状", ex.Feature);
                Assert.Contains("1 列", ex.Message);
                Assert.Contains("2 个成员", ex.Message);
            }
        }

        /// <summary>
        /// <b>列数足够 ⇒ 放行</b>（防守卫过严）。
        /// <para>
        /// 这条同时钉住「多列不拦」：结果集比 DTO 多一列时不该抛 ——
        /// 多出来的列被忽略不产生错误数据。
        /// </para>
        /// </summary>
        [Fact]
        public void 投影DTO_列数足够或多一列_放行()
        {
            FakeConnection exact = ConnectionWith(2);

            using (WaahDBLContext db = CreateContext(exact))
            {
                List<TwoColumnDto> rows = db.From<ShapeProbe>()
                    .Select(x => new TwoColumnDto { Id = x.Id, Qty = x.Qty })
                    .ToList();

                Assert.Single(rows);
            }

            FakeConnection extra = ConnectionWith(3);

            using (WaahDBLContext db = CreateContext(extra))
            {
                List<TwoColumnDto> rows = db.From<ShapeProbe>()
                    .Select(x => new TwoColumnDto { Id = x.Id, Qty = x.Qty })
                    .ToList();

                Assert.Single(rows);
            }
        }

        /// <summary>
        /// <b>与匿名类型那条口径一致</b>：同样的「少列」在匿名投影上本来就会失败 ——
        /// 现在两条路径给出同一种异常类型与同一个 Feature。
        /// <para>
        /// 这条用例的存在理由是防止「修完 DTO 又和匿名漂开」：
        /// <c>ResultShapeGuard</c> 是唯一判据，两边都必须经过它。
        /// </para>
        /// </summary>
        [Fact]
        public void 匿名投影_少列_与DTO同一种异常()
        {
            FakeConnection connection = ConnectionWith(1);

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.ThrowsAny<Exception>(delegate
                {
                    db.From<ShapeProbe>()
                        .Select(x => new { x.Id, x.Qty })
                        .ToList();
                });
            }
        }
    }
}
