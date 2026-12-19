using System;
using System.Reflection;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// 单个列的元数据。构建后只读（V15 §2.2）。
    /// <para>
    /// 只允许 Metadata 层内部构造——外部拿到的一定是构建产物，
    /// 不存在"手工造一个列元数据去骗过校验"的路径。
    /// </para>
    /// </summary>
    public sealed class ColumnInfo
    {
        /// <summary>对应的 CLR 属性。</summary>
        public PropertyInfo Property { get; private set; }

        /// <summary>
        /// 写入该列的编译委托（懒加载，D284）。
        /// <para>
        /// <b>为什么要挂在 ColumnInfo 上而不是每次从缓存查</b>：物化循环里「每格查一次
        /// <c>ConcurrentDictionary</c>」的开销（约 10–20ns）恰好抵消了委托相对
        /// <c>SetValue</c> 的收益 —— 实测反而慢 28%（304ms vs 238ms / 10 万格）。
        /// 列元数据本身是缓存复用的，把委托一并挂在这里，循环里就只剩一次字段读取。
        /// </para>
        /// </summary>
        private Action<object, object> _setter;

        /// <summary>取该列的写入委托（首次访问时编译并缓存）。</summary>
        internal Action<object, object> Setter
        {
            get
            {
                if (_setter == null)
                {
                    _setter = PropertyAccessor.Setter(Property);
                }

                return _setter;
            }
        }

        /// <summary>CLR 属性名。</summary>
        public string PropertyName { get; private set; }

        /// <summary>数据库列名（缺省 = 属性名原样，恒等不转换）。</summary>
        public string ColumnName { get; private set; }

        /// <summary>CLR 类型（未剥可空外壳）。</summary>
        public Type ClrType { get; private set; }

        /// <summary>是否主键（D27：只能由 <c>[Column(IsPrimary = true)]</c> 显式声明）。</summary>
        public bool IsPrimary { get; private set; }

        /// <summary>是否自增列。</summary>
        public bool IsIdentity { get; private set; }

        /// <summary>是否单列唯一。</summary>
        public bool IsUnique { get; private set; }

        /// <summary>组合唯一分组名，可为 null。</summary>
        public string UniqueGroup { get; private set; }

        /// <summary>是否可空。</summary>
        public bool IsNullable { get; private set; }

        /// <summary>字符串长度（0 = 未指定）。</summary>
        public int Length { get; private set; }

        /// <summary>decimal 精度（0 = 未指定，落文档缺省 (18,6)）。</summary>
        public int Precision { get; private set; }

        /// <summary>decimal 小数位（0 = 未指定）。</summary>
        public int Scale { get; private set; }

        /// <summary>参数声明类型的字符串逃生舱，可为 null（见 <see cref="ColumnAttribute.DbType"/>）。</summary>
        public string ExplicitDbType { get; private set; }

        /// <summary>
        /// <c>TimeSpan</c> 列是否按「时刻」绑定（仅 SQL Server 有意义，D180）。
        /// 为 false（默认）时按「时长」绑定：<c>bigint</c> + <c>TimeSpan.Ticks</c>。
        /// </summary>
        public bool StoreTimeSpanAsTime { get; private set; }

        /// <summary>
        /// <b>该列的读写值转换器</b>（D289）—— 来自属性上的 <see cref="ValueConverterAttribute"/>。
        /// <para>null = 不转换（走原有类型强转）。读写两条路径都直接读这里。</para>
        /// </summary>
        public IValueConverter Converter { get; private set; }

        /// <summary>
        /// <b>给驱动看的类型</b>（D289）—— 有转换器时是转换器的 <c>TProvider</c>，否则等于 <see cref="ClrType"/>。
        /// <para>
        /// <b>为什么它必须与 ClrType 分开</b>：绑定参数时驱动需要的是"转换后的形状"。
        /// 例如 <c>decimal</c> 属性用「分↔元」转换器存 <c>int</c>：参数若按 <c>decimal</c> 声明，
        /// <c>ParameterBinder</c> 会对一个 <c>int</c> 做 <c>(decimal)value</c> —— 直接抛
        /// <c>InvalidCastException</c>。按 <see cref="ProviderType"/> 声明才是对的。
        /// </para>
        /// </summary>
        public Type ProviderType
        {
            get { return Converter == null ? ClrType : Converter.ProviderType; }
        }

        /// <summary>
        /// 由 Metadata 层构造。
        /// </summary>
        /// <param name="property">CLR 属性。</param>
        /// <param name="attribute">该属性上的 <see cref="ColumnAttribute"/>，可为 null。</param>
        internal ColumnInfo(PropertyInfo property, ColumnAttribute attribute)
        {
            Property = property;
            PropertyName = property.Name;
            ClrType = property.PropertyType;

            ColumnName = attribute == null || string.IsNullOrEmpty(attribute.Name)
                ? property.Name
                : attribute.Name;

            IsPrimary = attribute != null && attribute.IsPrimary;
            IsIdentity = attribute != null && attribute.IsIdentity;
            IsUnique = attribute != null && attribute.IsUnique;
            UniqueGroup = attribute == null ? null : attribute.UniqueGroup;
            IsNullable = attribute != null && attribute.IsNullable;
            Length = attribute == null ? 0 : attribute.Length;
            Precision = attribute == null ? 0 : attribute.Precision;
            Scale = attribute == null ? 0 : attribute.Scale;
            ExplicitDbType = attribute == null ? null : attribute.DbType;
            StoreTimeSpanAsTime = attribute != null && attribute.StoreTimeSpanAsTime;

            // ★ 值转换器在**构造期**解析一次（D289）。
            //   ColumnInfo 随 TableInfo 进进程级缓存，特性也是进程级静态信息 —— 二者生命周期一致，
            //   所以可以在这里固化。⚠️ 不要在这里塞"每个 Context 不同的配置"—— 例如曾经的全局注册表，
            //   那会让第一个 Context 的注册污染进程内所有 Context（该能力已整块删除，见 D289 的 L5）。
            Converter = ValueConverterCache.Get(property);
        }

        /// <summary>
        /// <b>写路径 + 翻译期常量</b>：模型值 → 要绑给驱动的值（D289）。
        /// <para>
        /// 三步：<b>转换</b>（<c>ToProvider</c>）→ <b>归一</b>（按 <see cref="ProviderType"/> 强转）
        /// → 返回。null 直接返回 null（不调转换器，对齐 EF Core 的约定）。
        /// </para>
        /// <para>
        /// ★ 所有写入路径（`ParameterCollector` / 翻译期常量）都只调这个方法 ——
        /// 转换逻辑只有一处，不会出现"实体写转换了、Where 里的常量没转"。
        /// </para>
        /// </summary>
        internal object ToProviderValue(object modelValue)
        {
            if (Converter == null || modelValue == null)
            {
                return modelValue;
            }

            object provider = Converter.ToProvider(modelValue);

            if (provider == null)
            {
                return null;
            }

            // 归一：转换器的输出未必是它声明的 TProvider（例如返回 int 而 TProvider 是 long）。
            return Materialize.EntityReader.CoerceScalar(provider, ProviderType);
        }

        /// <summary>
        /// <b>读路径</b>：驱动值 → 模型值（D289）。
        /// <para>
        /// 三步：<b>归一</b>（按 <see cref="ProviderType"/> 强转，吸收 SQLite 的 long / Oracle 的 decimal）
        /// → <b>转换</b>（<c>ToModel</c>）→ 返回。null 直接返回 null。
        /// </para>
        /// <para>
        /// 没有转换器时退化为原来的 <c>CoerceScalar(raw, ClrType)</c>，行为与改动前完全一致。
        /// </para>
        /// </summary>
        internal object ToModelValue(object providerValue)
        {
            if (Converter == null)
            {
                return Materialize.EntityReader.CoerceScalar(providerValue, ClrType);
            }

            if (providerValue == null)
            {
                return null;
            }

            object normalized = Materialize.EntityReader.CoerceScalar(providerValue, ProviderType);
            return Converter.ToModel(normalized);
        }

        /// <summary>
        /// 列名在 SQL 里的限定形式（别名若存在则带前缀由渲染器负责，本方法只管列名本身）。
        /// </summary>
        /// <returns>数据库列名。</returns>
        public override string ToString()
        {
            return ColumnName;
        }

        /// <summary>
        /// 为「投影类型」构造列元数据（子查询 JOIN 的右表，主计划 §4.3.4）。
        /// <para>
        /// 投影类型（匿名类型 / DTO）没有 <c>[Column]</c> 特性，列名 = 属性名恒等。
        /// 这与实体列「<c>ColumnName = 属性名原样</c>」的缺省规则一致——投影列别名就是属性名。
        /// </para>
        /// </summary>
        /// <param name="property">投影类型的属性。</param>
        /// <returns>列元数据（ColumnName = 属性名）。</returns>
        internal static ColumnInfo ForProjection(PropertyInfo property)
        {
            // 构造里已解析 [ValueConverter]，投影 DTO 的属性同样受益（D289）。
            return new ColumnInfo(property, null);
        }
    }
}
