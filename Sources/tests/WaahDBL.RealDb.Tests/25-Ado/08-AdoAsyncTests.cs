using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ado
{
    /// <summary>
    /// <b>ADO 逃生舱的异步三兄弟在五家真库上真的能跑</b>（2026-11-10 覆盖审计补齐）。
    /// <para>
    /// <b>为什么补这一组</b>：扫描公共 API 的测试引用时发现
    /// <c>ExecuteSqlAsync</c> / <c>SqlScalarAsync</c> <b>零引用</b> —— 同步版在真库用例里
    /// 被大量使用（建表 / 清表），异步版一次都没跑过。而本库的异步历史上恰好出过问题
    /// （D152「假异步」：<c>ExecuteBulkAsync</c> 曾经同步执行再包一层 <c>Task</c>），
    /// 所以「异步分支从未被真库执行过」这件事本身值得钉住。
    /// </para>
    /// <para>
    /// <b>断言什么</b>：不是「没抛异常」，而是<b>返回值语义</b> ——
    /// 标量真的读回 <c>1</c>、查询真的读回一行、非查询真的返回影响行数。
    /// 异步路径若把命令建错（漏参、漏 CommandText、复用已释放的命令），
    /// 这三条里至少有一条会红。
    /// </para>
    /// <para>
    /// <b>为什么用 <c>DELETE … WHERE 1 = 0</c></b>：它对任何表都合法、且必然影响 0 行 ——
    /// 既能验证「异步执行 DML 通了」，又<b>不依赖具体列名、不改动任何数据</b>，
    /// 于是不需要在这条用例里关心 Scratch 表的 schema。
    /// </para>
    /// </summary>
    /// <summary>
    /// 原生 SQL 查询的载体：<b>列名必须与属性对得上</b>（D196 的双向覆盖要求）。
    /// <para>
    /// 这里不能用 <c>SqlQueryAsync&lt;long&gt;</c> —— <c>SqlQuery&lt;T&gt;</c> 的 <c>T</c> 是
    /// <b>实体</b>（走反射映射），不是标量；拿 <c>long</c> 当实体时 <c>SELECT 1</c> 的列名
    /// <c>"1"</c> 找不到同名属性，会被 D196 的守卫正确拦下。标量请用 <c>SqlScalarAsync</c>。
    /// </para>
    /// </summary>
    public class AdoScalarRow
    {
        /// <summary>值（对应 SQL 里的 <c>AS value</c>）。</summary>
        [Column(Name = "value")]
        public long Value { get; set; }
    }

    public class AdoAsyncTests
    {
        /// <summary>各家的「无表取常量」写法（Oracle 必须带 <c>FROM DUAL</c>）。</summary>
        private static string ScalarOne(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? "SELECT 1 AS value FROM DUAL" : "SELECT 1 AS value";
        }

        /// <summary>
        /// <c>SqlScalarAsync</c>：异步读回标量，五家结果都应是 <c>1</c>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task Ado_SqlScalarAsync_读回标量(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                long value = await db.Ado.SqlScalarAsync<long>(ScalarOne(engine));

                Assert.Equal(1L, value);
            }
        }

        /// <summary>
        /// <c>SqlQueryAsync</c>：异步读回结果集，应恰好一行、值为 <c>1</c>。
        /// <para>
        /// 与标量那条的区别：这条走<b>读器 + 行映射</b>（读器的异步释放也要过一遍），
        /// 标量那条只走 <c>ExecuteScalarAsync</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task Ado_SqlQueryAsync_读回结果集(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                List<AdoScalarRow> rows = await db.Ado.SqlQueryAsync<AdoScalarRow>(ScalarOne(engine));

                Assert.Single(rows);
                Assert.Equal(1L, rows[0].Value);
            }
        }

        /// <summary>
        /// <c>ExecuteSqlAsync</c>：异步执行 DML，返回<b>真实影响行数</b>（此处恒为 0）。
        /// <para>
        /// 若异步路径把 <c>ExecuteNonQuery</c> 写成了 <c>ExecuteScalar</c>，
        /// 返回值会变成 <c>null</c> / <c>-1</c> 而不是 0，这条会红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task Ado_ExecuteSqlAsync_返回影响行数(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);

                try
                {
                    int affected = await db.Ado.ExecuteSqlAsync(
                        "DELETE FROM " + RealDbScratch.Rel(engine) + " WHERE 1 = 0");

                    Assert.Equal(0, affected);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
