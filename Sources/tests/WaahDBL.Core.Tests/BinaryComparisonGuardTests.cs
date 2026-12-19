using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>二进制比较门禁用例的载体表（列名刻意与属性名不同，避开「同名即恒对」）。</summary>
    [Table("t_bin")]
    public class BinProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>二进制列。</summary>
        [Column(Name = "payload")]
        public byte[] Payload { get; set; }
    }

    /// <summary>
    /// <b>二进制列按值比较的构建期门禁</b>（D178）。
    /// <para>
    /// 背景：真库实测 Oracle 的 <c>BLOB</c> <b>不能</b>按值比较 ——
    /// <c>Where(x =&gt; x.Payload == bytes)</c> 渲染成 <c>"payload" = :p0</c> 后直接
    /// <c>ORA-00932: 数据类型不一致: 应为 -, 但却获得 BLOB</c>。另外四家都能直接比。
    /// 本库按「宁可构建期否决，也不静默降级」处理：能力位为假时<b>渲染前</b>就抛，
    /// 报文给出 <c>DBMS_LOB.COMPARE</c> 的绕法。
    /// </para>
    /// <para>
    /// 这里用核心层的测试方言（<c>TestDialect</c>）构造两种形态：能力齐备（放行）与
    /// 「Oracle 形态」（否决）—— 不必连数据库就能锁住门禁本身。
    /// </para>
    /// </summary>
    public class BinaryComparisonGuardTests
    {
        private static WaahDBLContext CreateContext(bool supportsBinaryEquality)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, false, true, true,
                WaahDBL.Dialect.SetOperationGroupingModel.IntersectTighter, supportsBinaryEquality);
            return new WaahDBLContext(options);
        }

        /// <summary>能力为真时，相等比较照常渲染成 <c>= @p</c>。</summary>
        [Fact]
        public void 支持二进制比较时_正常渲染()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                byte[] value = new byte[] { 1, 2, 3 };

                string sql = db.From<BinProbe>().Where(x => x.Payload == value).ToRendered().Sql;

                Assert.Equal("SELECT \"Id\", \"payload\" FROM \"t_bin\" WHERE \"payload\" = @p0", sql);
            }
        }

        /// <summary>能力为假时，构建期抛且报文点明 BLOB 与绕法。</summary>
        [Fact]
        public void 不支持二进制比较时_构建期否决()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                byte[] value = new byte[] { 1, 2, 3 };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<BinProbe>().Where(x => x.Payload == value).ToRendered();
                });

                Assert.Contains("BLOB", ex.Message);
                Assert.Contains("DBMS_LOB.COMPARE", ex.Message);
            }
        }

        /// <summary>不等比较同样被拦（LOB 也没有 <c>&lt;&gt;</c> 语义）。</summary>
        [Fact]
        public void 不支持二进制比较时_不等比较也被否决()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                byte[] value = new byte[] { 1 };

                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<BinProbe>().Where(x => x.Payload != value).ToRendered();
                });
            }
        }

        /// <summary>
        /// <b><c>IN</c> 列表同样被拦</b>（P43）。
        /// <para>
        /// <b>缺陷形态</b>：门禁只挂在「比较运算」那一处，于是
        /// <c>Where(x =&gt; x.Payload == bytes)</c> 构建期就被拒（并给出 <c>DBMS_LOB.COMPARE</c> 的绕法），
        /// 而 <c>Where(x =&gt; x.Payload.In(list))</c> 一路渲染成 <c>"payload" IN (:p0, :p1)</c>，
        /// 到 Oracle 才报 <c>ORA-00932</c> —— 同一类「BLOB 没有可比较的值语义」被两个入口判成两件事。
        /// 「构建期否决」不认「换个写法就漏」。
        /// </para>
        /// </summary>
        [Fact]
        public void 不支持二进制比较时_IN列表也被否决()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                System.Collections.Generic.List<byte[]> values = new System.Collections.Generic.List<byte[]>
                {
                    new byte[] { 1 },
                    new byte[] { 2 }
                };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<BinProbe>().Where(x => x.Payload.In(values)).ToRendered();
                });

                Assert.Contains("BLOB", ex.Message);
            }
        }

        /// <summary>
        /// <b>判空不受影响</b>：<c>x.Payload == null</c> 走 <c>IS NULL</c>，是合法写法。
        /// <para>
        /// 这条是「门禁别开太大」的守卫：若不先处理 null 分支就检查 byte[] 类型，
        /// 所有判空都会被误杀。
        /// </para>
        /// </summary>
        [Fact]
        public void 判空不受门禁影响()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                string sql = db.From<BinProbe>().Where(x => x.Payload == null).ToRendered().Sql;

                Assert.Equal("SELECT \"Id\", \"payload\" FROM \"t_bin\" WHERE \"payload\" IS NULL", sql);
            }
        }
    }
}
