using System;
using System.Runtime.CompilerServices;

namespace WaahDBL.Materialize
{
    /// <summary>
    /// C# 编译器生成的<b>匿名类型</b>判定 —— 投影链与集合运算链共用的<b>唯一</b>判据。
    /// <para>
    /// <b>为什么必须收口到一处</b>：匿名类型在两条物化路径上有同一个特殊地位 ——
    /// 它的属性全部<b>只读</b>（可写属性数为 0），所以「逐属性 SetValue」那条路走不通，
    /// 只能按<b>构造参数序</b>造对象。判错了后果很具体：
    /// <list type="bullet">
    /// <item>把匿名类型当 DTO ⇒ <c>Activator.CreateInstance</c> 抛
    /// <c>MissingMethodException</c>（匿名类型没有公开无参构造，实测踩到）；</item>
    /// <item>把 <c>string</c> / <c>byte[]</c> / <c>Guid</c> 这类<b>标量引用类型</b>误判成匿名类型
    /// ⇒ 它们的巧合构造器（如 <c>string(char[])</c>，参数个数恰好等于单列投影的 1 列）
    /// 会被 <c>Invoke</c>，<c>Select(s =&gt; s.Name)</c> 直接炸。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>判据</b>取两个稳定特征（编译器生成 + 类型名含 <c>AnonymousType</c>），
    /// 二者合起来足以与 BCL 标量引用类型区分：<c>string</c> 虽也是 sealed，但既非
    /// <c>[CompilerGenerated]</c>，名字里也没有 <c>AnonymousType</c>。
    /// </para>
    /// </summary>
    internal static class AnonymousTypes
    {
        /// <summary><paramref name="type"/> 是否为 C# 编译器生成的匿名类型（<c>null</c> 恒为 <c>false</c>）。</summary>
        internal static bool Is(Type type)
        {
            if (type == null)
            {
                return false;
            }

            return type.IsDefined(typeof(CompilerGeneratedAttribute), false)
                && type.Name.Contains("AnonymousType");
        }
    }
}
