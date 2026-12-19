namespace WaahDBL.Dialect
{
    /// <summary>
    /// 声明「本方言能提供自己的语句渲染器」—— provider 实现它即接管 SQL 生成。
    /// <para>
    /// Core 只看这个接口，不关心拿到的渲染器内部怎么拼装；
    /// <b>不实现本接口的方言无法使用</b>（构造 <see cref="WaahDBL.WaahDBLContext"/> 时抛错）。
    /// 第三方要接入新数据库：新建 provider 项目 + 实现本接口 + 注册，无需改动 Core。
    /// </para>
    /// <para>
    /// <b>为什么用"工厂"而不是让方言类型直接实现 <see cref="IQueryRenderer"/>：</b>
    /// 渲染器是<b>每次渲染一个</b>的可变对象（持有输出缓冲、参数表、当前多表形态等状态）；
    /// 而方言实例是<b>无状态、可共享</b>的数据体（<see cref="IDialect"/> 的纪律）。
    /// 让方言只当工厂、把可变状态留在产出的渲染器里，两者的生命周期才不互相污染 ——
    /// 否则同一个方言实例被两个查询并发使用时，渲染状态会串。
    /// </para>
    /// </summary>
    public interface IQueryRendererProvider
    {
        /// <summary>
        /// 建一个本方言的渲染器实例。
        /// </summary>
        /// <returns>渲染器（每次调用都应返回<b>新实例</b>）。</returns>
        IQueryRenderer CreateRenderer();
    }
}
