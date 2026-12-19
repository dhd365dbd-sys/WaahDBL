using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// <b>共用临时表</b>的测试类集合：同名的类<b>串行</b>执行，不同名的仍然并行。
    /// <para>
    /// 为什么必须有这个：<see cref="RealDbScratch"/> 只有一张 <c>waahdbltest.smoke_scratch</c>，
    /// 每条 DML 用例都「先 DROP 再 CREATE」。xunit 默认按<b>测试类</b>并行 ——
    /// 一个类在 DROP 时另一个类刚建好表，两边就互相拆台，失败信息会指向
    /// 「表不存在」这类与实现无关的地方。
    /// </para>
    /// <para>
    /// 这条约束是<b>结构性的</b>：只要用例碰这张表，就必须挂上本 Collection；
    /// 漏挂不会编译失败，只会在并行时偶发红 —— 所以 DML 目录下的类一律先加它。
    /// </para>
    /// <para>
    /// 只读用例（SELECT / 函数 / 布尔）不碰临时表，<b>不加</b>，仍可并行 ——
    /// 全部串行会让 100 多条用例白等。
    /// </para>
    /// </summary>
    [CollectionDefinition(ScratchCollection.Name)]
    public sealed class ScratchCollection
    {
        /// <summary>集合名。用常量而不是散落的字面量，避免写错一个字符就静默失去串行保证。</summary>
        public const string Name = "scratch-table";
    }
}
