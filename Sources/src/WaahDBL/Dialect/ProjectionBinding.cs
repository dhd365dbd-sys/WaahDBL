using System;
using System.Collections.Generic;
using System.Reflection;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 投影绑定：把结果对象的一个「属性槽位」与 SELECT 输出列对应起来（P28 整体实体投影）。
    /// <para>
    /// <b>为什么需要它</b>：<see cref="RenderedSql"/> 原先只有 SQL 文本 + 参数清单，物化层
    /// 靠「属性下标 ↔ 列下标」隐式对齐；一旦投影里出现「整实体展开」（一个属性对应 <b>N</b> 列）
    /// 或「同一列投多次」（去重后一个列喂多个属性），隐式对齐就不再成立。绑定表把
    /// 「哪个列喂哪个属性」变成显式结构，渲染结果因此<b>自包含</b>。
    /// </para>
    /// <para>
    /// 两种节点：
    /// ① <b>标量</b>（<see cref="Children"/> = <c>null</c>）：<see cref="ColumnIndex"/> ≥ 0，
    ///    指向去重后的 SELECT 列序号，值经 <c>Coerce</c> 归一化后写入 <see cref="Member"/>；
    /// ② <b>容器</b>（<see cref="Children"/> ≠ <c>null</c>）：先把 <see cref="Children"/>
    ///    递归物化成一个 <see cref="TargetType"/> 实例，再整体写入 <see cref="Member"/>。
    /// </para>
    /// <para>
    /// <b>P29：容器可以任意层嵌套</b>（<c>new { L = new { Order = o } }</c>），树深无上限。
    /// 物化按 <see cref="Children"/> 的顺序读：
    /// <see cref="Ctor"/> 为 <c>null</c> ⇒ 无参构造 + 逐成员赋值；
    /// <see cref="Ctor"/> 非 <c>null</c> ⇒ 各子槽位的值按序作构造实参（匿名类型只能这样造）。
    /// </para>
    /// <para>
    /// ⚠️ <b>一个列可以被多个绑定引用</b>（同源列去重后「一列喂多属性」），所以
    /// 「列 → 属性」的<b>反查不唯一</b>，反向解析必须取全部命中而不是第一个。
    /// </para>
    /// </summary>
    public sealed class ProjectionBinding
    {
        /// <summary>目标成员（结果对象上的属性 / 字段）。容器节点时也指向该属性；根为 <c>null</c>。</summary>
        public MemberInfo Member { get; internal set; }

        /// <summary>目标 CLR 类型（物化时 <c>Coerce</c> 的归一化依据）。</summary>
        public Type TargetType { get; internal set; }

        /// <summary>
        /// 对应 SELECT 输出列序号（0 起，<b>去重后</b>）。
        /// 容器节点不直接占列，恒为 <c>-1</c>。
        /// </summary>
        public int ColumnIndex { get; internal set; }

        /// <summary>对应 SQL 列别名（我们生成，可控大小写）；容器节点为 <c>null</c>。</summary>
        public string SqlAlias { get; internal set; }

        /// <summary>
        /// 子绑定（成员 = 嵌套对象 / 整实体时非空）；标量列恒为 <c>null</c>。
        /// 子绑定的 <see cref="ColumnIndex"/> 指向同一份 SELECT 输出。
        /// </summary>
        public List<ProjectionBinding> Children { get; internal set; }

        /// <summary>
        /// 造对象的构造函数（P29）。<c>null</c> = 目标类型有公开无参构造，走「无参构造 + 逐成员赋值」；
        /// 非 <c>null</c> = 该类型没有无参构造（如匿名类型），按 <see cref="Children"/> 顺序作实参
        /// <c>Invoke</c>。
        /// <para>
        /// ⚠️ 只在<b>容器</b>节点上有意义；标量节点恒为 <c>null</c>。
        /// </para>
        /// </summary>
        public ConstructorInfo Ctor { get; internal set; }

        /// <summary>构造一个空绑定（默认标量容器：不占列、无子节点、无自定义构造）。</summary>
        public ProjectionBinding()
        {
            ColumnIndex = -1;
        }
    }
}
