namespace WaahDBL.Dialect
{
    /// <summary>
    /// 「小数的物理存储形态」方言钩子 —— 决定 <c>decimal</c> 参数应绑定成哪种 ADO.NET 类型。
    /// <para>
    /// <b>为什么需要它</b>：SQLite 没有十进制类型，数值只有 <c>INTEGER</c> / <c>REAL</c>
    /// （本库的建表 DDL 把金额列建成 <c>REAL</c>），而 <c>Microsoft.Data.Sqlite</c> 对
    /// <c>DbType.Decimal</c> 的处理是<b>转成 TEXT 绑定</b>。这会造成一个<b>静默的语义错误</b>：
    /// </para>
    /// <list type="bullet">
    /// <item>比较左侧是<b>列</b>时：SQLite 的列亲和性（REAL）会把 TEXT 转回 REAL，
    /// <c>amount &gt; 60m</c> 正常；</item>
    /// <item>比较左侧是<b>表达式</b>（如聚合子查询 <c>(SELECT SUM(..))</c>）时：表达式没有列亲和性，
    /// 于是按 SQLite 的类型序比较（NULL &lt; INTEGER/REAL &lt; TEXT &lt; BLOB），
    /// <c>REAL &gt; TEXT</c> <b>恒为 false</b> —— 查询静默返回空集，既不报错也看不出原因。</item>
    /// </list>
    /// <para>
    /// <b>消费点唯一</b>：<c>WaahDBLContext.AddRawParameter</c> 在建参数时判断 ——
    /// 若方言声明「小数按 REAL 存」，把 <c>DbType.Decimal</c> 换成 <c>DbType.Double</c>，
    /// 与库里的 REAL 存储形态保持一致。
    /// </para>
    /// <para>
    /// <b>不实现本接口 = 有原生十进制</b>（沿用「转型取用」惯例，见 <see cref="IIdentifierDialect"/>），
    /// 即按 <c>DbType.Decimal</c> 绑定、行为不变。因此这是向后兼容的增量，
    /// 第三方 provider 不实现也能编译通过。
    /// </para>
    /// <para>
    /// <b>精度代价（D178 起不再是静默的）</b>：REAL 即 IEEE 754 双精度，只有约 <b>15–16 位有效数字</b>。
    /// 真库实测：写入 <c>123456789012.123456</c>（18 位）读回变成 <c>123456789012.123</c> ——
    /// 不报错、不告警。本库现在的口径是：绑定前先做一次<b>往返判定</b>
    /// （<c>decimal → double → decimal</c> 是否仍相等），不相等就抛
    /// <c>NotSupportedException</c>，报文给出三条出路（存字符串 / 放大成整数 / 自己先转 double）。
    /// </para>
    /// <para>
    /// <b>判据是「往返相等」而不是位数</b>：<c>1000000000000000000m</c> 有 19 位但能被 double
    /// 精确表示（2^18 × 5^18），照常放行；只有真正会变形的值才拦。
    /// </para>
    /// </summary>
    public interface IDecimalStorageDialect
    {
        /// <summary>
        /// 该方言是否把小数以 IEEE 双精度（REAL）存储 —— 即<b>没有原生十进制类型</b>。
        /// 为 <c>true</c> 时，<c>decimal</c> 参数按 <c>DbType.Double</c> 绑定。
        /// </summary>
        bool StoresDecimalAsReal { get; }
    }
}
