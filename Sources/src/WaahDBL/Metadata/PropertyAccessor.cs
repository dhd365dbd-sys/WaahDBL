using System;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// <b>属性写入的编译委托缓存</b>（D284）—— 替换物化热路径上的 <see cref="PropertyInfo.SetValue(object, object, object[])"/>。
    /// <para>
    /// <b>为什么需要它</b>：物化是「每行 × 每列」的最内层循环。百万行 × 10 列 = 一千万次赋值，
    /// <c>SetValue</c> 每次约 <b>17ns</b>（实测，见下），一千万次就是 <b>170ms</b> 纯反射开销；
    /// 换成编译好的委托后约 <b>3ns</b>（<b>5.7x</b>）。高 QPS 下每次查询都付这笔钱。
    /// </para>
    /// <para>
    /// <b>实测数据</b>（100 万次 <c>decimal</c> 属性赋值，Debug 配置、本机）：
    /// <code>
    /// PropertyInfo.SetValue      : 16–17 ms
    /// 编译委托（本类）            :  3 ms    ⇒ 5.3–5.7x
    /// Activator.CreateInstance&lt;T&gt; :  20 ns/次（10 万次 2ms）—— 泛型版已被 JIT 特化，不再优化
    /// </code>
    /// </para>
    /// <para>
    /// <b>不做的事</b>：不改 <c>Activator.CreateInstance&lt;T&gt;()</c>。它只快 2 倍、绝对量小
    /// （百万行 20ms），而换掉它会改变「无无参构造」时的异常类型
    /// （<c>MissingMethodException</c> → <c>ArgumentException</c>），不值得。
    /// </para>
    /// <para>
    /// <b>异常语义的差异（已知且刻意）</b>：<c>SetValue</c> 在类型不匹配时抛
    /// <see cref="ArgumentException"/>，编译委托抛 <see cref="InvalidCastException"/>。
    /// 两者都是「列类型与属性类型不兼容」这一种配置错误的两种表述，调用方不做类型判别
    /// （物化路径上唯一处理的是 <c>OuterJoinNullGuard</c>，它在赋值之前）。
    /// </para>
    /// </summary>
    internal static class PropertyAccessor
    {
        /// <summary>
        /// 按 <see cref="PropertyInfo"/> 缓存的写入委托。
        /// <para>
        /// <b>为什么用 <c>Action&lt;object, object&gt;</c> 而不是强类型 <c>Action&lt;T, TCol&gt;</c></b>：
        /// 物化入口是泛型方法 <c>ReadCurrent&lt;T&gt;</c>，但列类型是运行期从 <see cref="ColumnInfo"/> 拿的，
        /// 要在编译期组合出 <c>Action&lt;T, TCol&gt;</c> 需要反射构造泛型方法并缓存 —— 复杂度换不到多少收益
        /// （装箱的 <c>object</c> 参数在 <c>Coerce</c> 返回时已经是装箱状态，本来就要拆）。
        /// </para>
        /// </summary>
        private static readonly ConcurrentDictionary<PropertyInfo, Action<object, object>> Setters =
            new ConcurrentDictionary<PropertyInfo, Action<object, object>>();

        /// <summary>取（并缓存）该属性的写入委托。</summary>
        /// <param name="property">目标属性；必须可写（有 setter）。</param>
        /// <returns>写入委托。</returns>
        internal static Action<object, object> Setter(PropertyInfo property)
        {
            Action<object, object> setter;
            if (Setters.TryGetValue(property, out setter))
            {
                return setter;
            }

            // 第一次见到这个属性才编译一次；之后所有行都走缓存。
            ParameterExpression target = Expression.Parameter(typeof(object), "target");
            ParameterExpression value = Expression.Parameter(typeof(object), "value");

            Expression body = Expression.Assign(
                Expression.Property(Expression.Convert(target, property.DeclaringType), property),
                Expression.Convert(value, property.PropertyType));

            setter = Expression.Lambda<Action<object, object>>(body, target, value).Compile();
            Setters[property] = setter;
            return setter;
        }
    }
}
