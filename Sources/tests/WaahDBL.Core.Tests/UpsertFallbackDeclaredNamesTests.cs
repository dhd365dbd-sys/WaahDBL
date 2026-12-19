using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>Upsert 的「降级副本」必须带上全部字段</b>（P44）。
    /// <para>
    /// <b>缺陷形态</b>：两处 <c>return new RenderedSql(rendered.Sql, rendered.Parameters) { FallbackOccurred = true }</c>
    /// 只抄了两个字段，<c>ExplicitPhysicalNames</c> 被丢掉。后果不是报错而是<b>误杀</b>：
    /// 会话丢失后，走「跳过无变化被降级」这条路的 Upsert，即使目标写的是 <c>db.Table("x")</c>
    /// 也会被「失效临时表名」守卫拦下 —— 而<b>同一张表走查询 / INSERT / UPDATE / DELETE 都不拦</b>。
    /// 用户看到的是「同一条 Upsert，加不加 <c>.OnlyUpdateWhenChanged()</c> 一个能跑一个不能」。
    /// </para>
    /// <para>
    /// 改法：<c>RenderedSql.AsFallback()</c> 一处复制<b>全部</b>字段，并把
    /// <c>FallbackOccurred</c> 的 setter 改成 <b>private</b> —— 那种"逐个抄字段"的写法从此
    /// <b>编译不过</b>，不需要靠人记住。
    /// </para>
    /// <para>
    /// <b>为什么没有端到端用例</b>：Core 的测试渲染器不认识 <c>UpsertNode</c>（它是只覆盖查询链的
    /// 最小渲染器），而 Dialect.Tests 里没有可复用的假连接来跑"临时表 + 会话丢失 + Upsert"这条链。
    /// 端到端那条路由由<b>编译期</b>保证（见上），这里钉的是"复制本身完整"。
    /// </para>
    /// </summary>
    public class UpsertFallbackDeclaredNamesTests
    {
        /// <summary>
        /// 行类型。★ 带 <c>Schema</c>：MySQL 的临时表必须能推出库名
        /// （<c>MapTempTableSchema</c> 在实体没声明 schema 时会直接抛）。
        /// </summary>
        [Table("t_upsert_probe", Schema = "db1")]
        public class UpsertProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        /// <summary>
        /// <b>直接钉住复制本身</b>：<see cref="RenderedSql.AsFallback"/> 必须把
        /// <c>ExplicitPhysicalNames</c> 带过去（端到端用例只能证明"这条路通了"，
        /// 这条证明"为什么通"）。
        /// </summary>
        [Fact]
        public void AsFallback_复制全部字段()
        {
            List<string> names = new List<string> { "hot" };
            RenderedSql original = new RenderedSql("SELECT 1", new List<ParameterSpec>());
            original.ExplicitPhysicalNames = names;

            RenderedSql copy = original.AsFallback();

            Assert.True(copy.FallbackOccurred);
            Assert.Same(original.Sql, copy.Sql);
            Assert.Same(original.Parameters, copy.Parameters);
            Assert.Same(names, copy.ExplicitPhysicalNames);
            Assert.Same(original.ProjectionBindings, copy.ProjectionBindings);

            // 原产物不能被污染：降级是"另拿一份"，不是"就地改"。
            Assert.False(original.FallbackOccurred);
        }
    }
}
