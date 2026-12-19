using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace WaahDBL
{
    /// <summary>
    /// <b>单列的读写值转换</b>（D289）—— 解决"数据库里存的和程序里的形状不同"。
    /// <para>
    /// <b>典型场景</b>：枚举 ↔ <c>"A"/"I"</c>、对象 ↔ JSON / CSV、明文 ↔ 加密、UTC ↔ 本地、分 ↔ 元。
    /// </para>
    /// <para>
    /// <b>这个接口是框架内部的桥</b>：业务代码不应该直接实现它，而是继承
    /// <see cref="ValueConverter{TModel,TProvider}"/>（那条路是强类型的，编译器替你检查两个方向）。
    /// 直接实现本接口只有一处需要：转换器的两个类型在编译期确定不了。
    /// </para>
    /// <para>
    /// ★ <b><c>null</c> 永远不会传进来</b>（对齐 EF Core 的约定）：
    /// 数据库里的 NULL 到实体里就是 <c>null</c>，反之亦然，不经过转换器。
    /// 这让实现简单很多，也让**同一个转换器能同时用在可空与非可空属性上**。
    /// 唯一不算 null 的是 <b>空串</b>（<c>""</c>）—— 它照常进入转换器。
    /// </para>
    /// </summary>
    public interface IValueConverter
    {
        /// <summary>
        /// <b>数据库侧的类型</b>（= <c>ValueConverter&lt;TModel, TProvider&gt;</c> 的 <c>TProvider</c>）。
        /// <para>
        /// <b>为什么需要它</b>：驱动返回的类型常与声明的类型不同一（SQLite 的 <c>INTEGER</c> 读回来是
        /// <c>long</c>、Oracle 的 <c>NUMBER(19)</c> 是 <c>decimal</c>），而转换器内部的强转
        /// （<c>(int)provider</c>）只接受精确类型。
        /// 框架用这个类型在<b>转换前后各归一一次</b>：
        /// </para>
        /// <code>
        /// 写： TModel ──ToProvider──→ TProvider ──(按 ProviderType 绑定)──→ 驱动
        /// 读： 驱动 ──(Coerce 到 ProviderType)──→ TProvider ──ToModel──→ TModel
        /// </code>
        /// <para>
        /// 少了这一步，SQLite 上一个 <c>int</c> 载体就会在 <c>(int)longValue</c> 处炸。
        /// </para>
        /// </summary>
        Type ProviderType { get; }

        /// <summary>
        /// <b>写</b>：模型值 → 数据库值。<paramref name="model"/> <b>保证非 null</b>。
        /// </summary>
        object ToProvider(object model);

        /// <summary>
        /// <b>读</b>：数据库值 → 模型值。<paramref name="provider"/> <b>保证非 null</b>。
        /// </summary>
        object ToModel(object provider);
    }

    /// <summary>
    /// <b>双向值转换器的强类型基类</b>（D289）—— 对齐 EF Core 的
    /// <c>ValueConverter&lt;TModel, TProvider&gt;</c>。
    /// <para>
    /// 两个方向都在<b>构造函数</b>里给出：漏写一个方向编译不过，写错类型也是编译期报错 ——
    /// 这正是"只用 <c>object</c> 接口"做不到的。
    /// </para>
    /// <example>
    /// <code>
    /// // 枚举 ↔ 单字符
    /// public sealed class StatusConverter : ValueConverter&lt;OrderStatus, string&gt;
    /// {
    ///     public StatusConverter()
    ///         : base(s => s == OrderStatus.Active ? "A" : "I",
    ///                s => s == "A" ? OrderStatus.Active : OrderStatus.Inactive)
    ///     { }
    /// }
    ///
    /// [Column(Name = "status")]
    /// [ValueConverter(typeof(StatusConverter))]
    /// public OrderStatus Status { get; set; }
    /// </code>
    /// </example>
    /// <para>
    /// ★ <b>两个函数都只会在非 null 值时被调用</b>（见 <see cref="IValueConverter"/> 的说明），
    /// 所以函数体里不需要判 null —— 这一条省掉了每个转换器的第一行。
    /// </para>
    /// <para>
    /// <b>能在哪些地方用</b>（P37 明确，与 FreeSql / SqlSugar 一致）：
    /// <list type="bullet">
    /// <item><b>支持</b>：<c>==</c> / <c>!=</c> / <c>&gt;</c> / <c>&lt;</c> / <c>IN</c> —— 右侧常量会按
    /// <c>ToProvider</c> 换成库侧形状再出库（例：元 1.5 → 分 150），比较结果正确；</item>
    /// <item><b>不支持</b>：算术（<c>+ - * / %</c>）与聚合（<c>Sum</c> / <c>Average</c> / <c>Min</c> / <c>Max</c>）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么后两者不行</b>：转换只发生在「值的进出」。SQL 里用的是<b>库侧形状</b>
    /// （如 decimal 元 → int 分），而算式在库侧按**库侧单位**计算、结果不会再乘回 100。
    /// 例：<c>.Where(x =&gt; x.Amount * 2 &gt; 10m)</c> 会渲染成 <c>amount * 2 &gt; 10</c>
    /// （amount 是「分」）—— 语义差 100 倍。
    /// </para>
    /// <para>
    /// ★ <b>本库的处理是构建期拒绝，不是算错</b>：这类表达式会在 <c>ToRendered()</c> 阶段抛
    /// <c>NotSupportedException</c>（Feature = <c>转换器列运算</c> / <c>转换器列聚合</c>），
    /// 消息里给出三条出路（<c>Sql.Raw</c> 按库侧单位写 / 不声明转换器 / 挪到业务层算）。
    /// FreeSql 的 MapType 文档把同一限制写成"仅 == 判断可用，无法实现 + - * /"，
    /// 但它只是"悄悄按库侧算"；本库按「构建期否决、绝不静默降级」改成抛。
    /// </para>
    /// <para>
    /// <b>当前可行的写法</b>：需要按库侧单位运算时绕开实体属性 —— 用 <c>Sql.Func</c> 或
    /// <c>Sql.Raw</c> 直接写库侧表达式，或者把该列<b>不声明转换器</b>、在业务层自己换算。
    /// </para>
    /// </summary>
    /// <typeparam name="TModel">实体属性的类型（模型侧）。</typeparam>
    /// <typeparam name="TProvider">数据库里实际存的类型（提供程序侧）。</typeparam>
    public abstract class ValueConverter<TModel, TProvider> : IValueConverter
    {
        private readonly Func<TModel, TProvider> _toProvider;
        private readonly Func<TProvider, TModel> _fromProvider;

        /// <summary>用两个方向构造。</summary>
        /// <param name="toProvider">写：模型值 → 数据库值（不会被传入 null）。</param>
        /// <param name="fromProvider">读：数据库值 → 模型值（不会被传入 null）。</param>
        protected ValueConverter(
            Func<TModel, TProvider> toProvider,
            Func<TProvider, TModel> fromProvider)
        {
            if (toProvider == null)
            {
                throw new ArgumentNullException("toProvider");
            }

            if (fromProvider == null)
            {
                // 只写一个方向 = "写进去读不出来"，比不转换更难查 —— 构造期就拒。
                throw new ArgumentNullException(
                    "fromProvider",
                    "值转换器必须双向。只给 toProvider 会把数据写成读不回来的形状。");
            }

            _toProvider = toProvider;
            _fromProvider = fromProvider;
        }

        /// <summary><b>数据库侧类型</b>（<c>TProvider</c>）。框架据此在转换前后归一。</summary>
        public Type ProviderType
        {
            get { return typeof(TProvider); }
        }

        /// <summary>强类型写：模型值 → 数据库值。</summary>
        public TProvider ConvertToProvider(TModel model)
        {
            return _toProvider(model);
        }

        /// <summary>强类型读：数据库值 → 模型值。</summary>
        public TModel ConvertFromProvider(TProvider provider)
        {
            return _fromProvider(provider);
        }

        object IValueConverter.ToProvider(object model)
        {
            return _toProvider((TModel)model);
        }

        object IValueConverter.ToModel(object provider)
        {
            return _fromProvider((TProvider)provider);
        }
    }

    /// <summary>
    /// <b>声明某一列用哪个转换器</b>（D289）—— 用户的主要入口。
    /// <para>
    /// 优先级：<b>本特性 &gt; 原有类型强转</b> —— 没有本特性的属性行为完全不变。
    /// </para>
    /// <para>
    /// ⚠️ <b>库不提供「按 CLR 类型全局注册」</b>：曾有 <c>ConverterRegistry</c>，但它只往内部字典里存、
    /// 没有任何代码读（调用成功却毫无效果），已于 2026-11-15 整块删除 ——
    /// 留着"设了却不生效"的 API 比没有更糟。现在只能逐属性标注；见 D289 的 L5。
    /// </para>
    /// <para>
    /// <b>转换器必须有无参构造函数</b>，且会被<b>缓存复用</b>（每列一个实例）——
    /// 所以转换器应当无状态。
    /// </para>
    /// <para>
    /// <b>类型白名单会自动放行</b>：标了本特性的属性即使类型不在
    /// <c>TypeRegistry</c> 白名单内（如 <c>List&lt;int&gt;</c>、<c>Dictionary</c>）也能映射 ——
    /// 因为原值根本不会交给驱动，写路径在绑参前就转成了白名单内的形状。
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
    public sealed class ValueConverterAttribute : Attribute
    {
        /// <summary>声明某一列使用 <paramref name="converterType"/> 做读写转换。</summary>
        /// <param name="converterType">实现 <see cref="IValueConverter"/> 的类型（需无参构造）。</param>
        public ValueConverterAttribute(Type converterType)
        {
            if (converterType == null)
            {
                throw new ArgumentNullException("converterType");
            }

            if (!typeof(IValueConverter).IsAssignableFrom(converterType))
            {
                throw new ArgumentException(
                    "类型 " + converterType.FullName + " 没有实现 " + typeof(IValueConverter).FullName
                    + "。推荐继承 " + typeof(ValueConverter<,>).FullName + "（强类型、双向）。",
                    "converterType");
            }

            ConverterType = converterType;
        }

        /// <summary>转换器类型。</summary>
        public Type ConverterType { get; private set; }
    }

    /// <summary>
    /// <b>成员 → 转换器</b>的缓存（D289）。
    /// <para>
    /// 读路径（每行 × 每列）和写路径（每个参数）都会查一次 —— 不能每次做反射。
    /// 这里按 <see cref="MemberInfo"/> 缓存，命中后只有一次字典查找。
    /// </para>
    /// <para>
    /// <b>缓存转换器实例</b>：所以转换器必须无状态（同一列的所有行/所有参数共用一个实例）。
    /// </para>
    /// </summary>
    internal static class ValueConverterCache
    {
        private static readonly ConcurrentDictionary<MemberInfo, IValueConverter> Cache =
            new ConcurrentDictionary<MemberInfo, IValueConverter>();

        /// <summary>
        /// 取该成员声明的转换器；没声明返回 null（走原有强转）。
        /// <para>
        /// <b>只认 <see cref="ValueConverterAttribute"/></b>。库没有"按类型全局注册"这条路径
        /// （见 <see cref="ValueConverterAttribute"/> 的说明）。
        /// </para>
        /// </summary>
        internal static IValueConverter Get(MemberInfo member)
        {
            if (member == null)
            {
                return null;
            }

            IValueConverter cached;

            if (Cache.TryGetValue(member, out cached))
            {
                return cached;
            }

            return Cache.GetOrAdd(member, Resolve);
        }

        private static IValueConverter Resolve(MemberInfo member)
        {
            ValueConverterAttribute attribute = member.GetCustomAttribute<ValueConverterAttribute>(true);

            if (attribute == null)
            {
                return null;
            }

            try
            {
                return (IValueConverter)Activator.CreateInstance(attribute.ConverterType);
            }
            catch (Exception ex)
            {
                // 构造失败必须立刻暴露：否则读的时候每行抛一次，写的时候每个参数抛一次。
                throw new InvalidOperationException(
                    "无法创建转换器 " + attribute.ConverterType.FullName
                    + "（成员 " + member.DeclaringType.Name + "." + member.Name + "）。"
                    + "转换器必须有无参构造函数。",
                    ex);
            }
        }
    }

    // ─────────────────────────── 内置转换器（对齐 EF Core 的常用几款）───────────────────────────

    /// <summary>
    /// <b>枚举 ↔ 名字串</b>（D289）—— 等价 EF 的 <c>EnumToStringConverter&lt;TEnum&gt;</c>。
    /// <para>
    /// 比默认的"存数字"可读，代价是列变成 <c>varchar</c> 且重命名枚举成员会改数据形状。
    /// </para>
    /// </summary>
    /// <typeparam name="TEnum">枚举类型。</typeparam>
    public sealed class EnumToStringConverter<TEnum> : ValueConverter<TEnum, string>
        where TEnum : struct
    {
        /// <summary>用枚举成员名做转换。</summary>
        public EnumToStringConverter()
            : base(v => v.ToString(), v => (TEnum)Enum.Parse(typeof(TEnum), v))
        {
        }
    }

    /// <summary>
    /// <b>枚举 ↔ 底层数字</b>（D289）—— 等价 EF 的 <c>EnumToNumberConverter</c>。
    /// <para>
    /// 与"默认行为"的区别：默认是按列类型走 <c>ParameterBinder</c> 的映射；
    /// 这个转换器把"存整数"这个决定**显式化**（例如列是 <c>varchar</c> 但要存 <c>"1"</c>）。
    /// </para>
    /// </summary>
    /// <typeparam name="TEnum">枚举类型。</typeparam>
    public sealed class EnumToNumberConverter<TEnum> : ValueConverter<TEnum, int>
        where TEnum : struct
    {
        /// <summary>用枚举的整数值做转换。</summary>
        public EnumToNumberConverter()
            : base(v => Convert.ToInt32(v, CultureInfo.InvariantCulture), v => (TEnum)Enum.ToObject(typeof(TEnum), v))
        {
        }
    }

    /// <summary>
    /// <b>bool ↔ "Y"/"N"</b>（D289）—— 等价 EF 的 <c>BoolToStringConverter</c> 默认形态。
    /// <para>
    /// 老系统常见：<c>char(1)</c> 存 <c>Y/N</c>。
    /// </para>
    /// <para>
    /// ★ <b>读方向：认 <c>Y/N</c>（不分大小写、忽略首尾空白），其余形态一律抛</b>（P48）。
    /// 原先写成 <c>v == "Y"</c>，于是 <c>"y"</c> / <c>"Y "</c>（<c>char(1)</c> 带空格）/
    /// <c>"true"</c> 全被读成 <c>false</c> —— <b>不报错、不错在别处，就是值错了</b>，
    /// 而这类列的正确值往往决定业务分支（是否已审核、是否启用）。
    /// 现在：认识的写法按语义给值，<b>不认识的写法大声抛</b>，并指出该换哪个转换器。
    /// </para>
    /// </summary>
    public sealed class BoolToYNStringConverter : ValueConverter<bool, string>
    {
        /// <summary>true → "Y"，false → "N"。</summary>
        public BoolToYNStringConverter()
            : base(v => v ? "Y" : "N", v => ParseYN(v))
        {
        }

        /// <summary>
        /// 读方向：<c>Y/N</c>（忽略大小写与首尾空白）→ <c>bool</c>；其它写法抛
        /// <see cref="WaahDBL.NotSupportedException"/>（Feature = <c>值转换器</c>）。
        /// </summary>
        /// <param name="value">库里的值（<b>保证非 null</b>，见 <see cref="IValueConverter"/>）。</param>
        /// <returns>对应的布尔值。</returns>
        private static bool ParseYN(string value)
        {
            string text = value.Trim();

            if (string.Equals(text, "Y", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(text, "N", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            throw new WaahDBL.NotSupportedException(
                "列里的值是「" + value + "」，而 BoolToYNStringConverter 只认 Y / N"
                + "（不分大小写、忽略首尾空白）。"
                + "★ 原先这里写成 v == \"Y\"，于是 \"y\" / \"Y \" / \"true\" 全部被读成 false —— "
                + "静默错值、不报错。现在改为大声拒绝，避免把业务判断建立在错值上。"
                + "两条改法：① 列里存的是 1/0 ⇒ 改用 BoolToZeroOneStringConverter；"
                + "② 其它形态（true/false 文本、中文「是/否」……）⇒ 自己写一个 "
                + "ValueConverter<bool, string>，读方向按实际数据决定认哪些写法。",
                "值转换器",
                null,
                null);
        }
    }

    /// <summary>
    /// <b>bool ↔ 0/1</b>（D289）—— 等价 EF 的 <c>BoolToZeroOneConverter</c>。
    /// <para>
    /// 用于"列是 <c>varchar(1)</c> 存 <c>"0"/"1"</c>"的情况（真正存 <c>bit</c>/<c>int</c> 时不需要它）。
    /// </para>
    /// <para>
    /// ★ <b>读方向：认 <c>"1"/"0"</c>（忽略首尾空白），其余形态一律抛</b>（P48）。
    /// 原先写成 <c>v == "1"</c>：<c>"1 "</c>（定长字符列补齐）/ <c>"01"</c> / <c>"true"</c>
    /// 都会被读成 <c>false</c> —— 静默错值。与 <see cref="BoolToYNStringConverter"/> 同一条修法。
    /// </para>
    /// </summary>
    public sealed class BoolToZeroOneStringConverter : ValueConverter<bool, string>
    {
        /// <summary>true → "1"，false → "0"。</summary>
        public BoolToZeroOneStringConverter()
            : base(v => v ? "1" : "0", v => ParseZeroOne(v))
        {
        }

        /// <summary>
        /// 读方向：<c>"1"/"0"</c>（忽略首尾空白）→ <c>bool</c>；其它写法抛
        /// <see cref="WaahDBL.NotSupportedException"/>（Feature = <c>值转换器</c>）。
        /// </summary>
        /// <param name="value">库里的值（<b>保证非 null</b>）。</param>
        /// <returns>对应的布尔值。</returns>
        private static bool ParseZeroOne(string value)
        {
            string text = value.Trim();

            if (string.Equals(text, "1", StringComparison.Ordinal))
            {
                return true;
            }

            if (string.Equals(text, "0", StringComparison.Ordinal))
            {
                return false;
            }

            throw new WaahDBL.NotSupportedException(
                "列里的值是「" + value + "」，而 BoolToZeroOneStringConverter 只认 \"1\" / \"0\""
                + "（忽略首尾空白）。"
                + "★ 原先这里写成 v == \"1\"，于是 \"1 \"（定长字符列补齐）/ \"01\" / \"true\" "
                + "全部被读成 false —— 静默错值、不报错。现在改为大声拒绝。"
                + "两条改法：① 列里存的是 Y/N ⇒ 改用 BoolToYNStringConverter；"
                + "② 其它形态 ⇒ 自己写一个 ValueConverter<bool, string>。",
                "值转换器",
                null,
                null);
        }
    }

    /// <summary>
    /// <b>Guid ↔ 字符串</b>（D289）—— 等同 EF 的 <c>GuidToStringConverter</c>。
    /// <para>
    /// 用于"列是 <c>varchar(36)</c> 而不是原生 <c>uniqueidentifier</c>/<c>uuid</c>"的场景。
    /// <c>D</c> 格式（带连字符），与 <c>Guid.ToString()</c> 一致。
    /// </para>
    /// </summary>
    public sealed class GuidToStringConverter : ValueConverter<Guid, string>
    {
        /// <summary>Guid ↔ 36 位带连字符字符串。</summary>
        public GuidToStringConverter()
            : base(v => v.ToString("D"), v => Guid.Parse(v))
        {
        }
    }
}
