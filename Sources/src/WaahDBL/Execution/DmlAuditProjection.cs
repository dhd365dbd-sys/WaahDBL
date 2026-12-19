using System;
using System.Collections.Generic;
using System.Reflection;
using WaahDBL.Metadata;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>把「值审计」应用到没有参数节点的批量通道上</b>（V90 / E1）。
    /// <para>
    /// <b>为什么需要它</b>：<c>db.Aop.AuditValue</c>（D124）的落地方式是「改写即将绑定的参数节点」，
    /// 这只覆盖<b>真的渲染出 SQL</b> 的那几条路。批量通道有两条路绕过了参数节点：
    /// </para>
    /// <list type="bullet">
    /// <item><c>UPDATE</c> 的 L3（临时表 + JOIN）：<c>DmlBulkExecutor</c> 拿的是<b>裸实体</b>，
    /// 直接把属性灌进 staging 表 —— 实测审计回调 <b>0 次</b>、改写值不落库；</item>
    /// <item><c>INSERT</c> 的原生批量（<c>SqlBulkCopy</c> / <c>LOAD DATA</c> / <c>INSERT ALL</c>）：
    /// 通道自己按属性读值，同样没有参数节点。</item>
    /// </list>
    /// <para>
    /// <b>做法</b>：先克隆一份行，把审计结果写进<b>克隆</b>，再把克隆交给通道 ——
    /// 这样既让审计生效，又遵守 D124「<b>不回写调用方实体</b>」的约定
    /// （改调用方的 POCO 是隐藏副作用）。
    /// </para>
    /// <para>
    /// ★ <b>每格恰好触发一次</b>：本方法在<b>选定的通道内</b>调用一次，
    /// 且只对 <c>auditColumns</c> 逐格调 <see cref="AuditValueBinder.Apply"/>。
    /// 与 L2 分支（<c>UpdateBuilder.BuildAuditedCellValues</c>）互斥 —— 两条分支各自审计自己那一次执行，
    /// 不会同一次执行里审两遍。
    /// </para>
    /// <para>
    /// ★ <b>无订阅者时返回 <c>null</c></b>：调用方据此回落到「裸实体」原路径，连克隆都不做（零开销）。
    /// </para>
    /// </summary>
    internal static class DmlAuditProjection
    {
        /// <summary>
        /// 浅拷贝委托（<c>object.MemberwiseClone</c> 的缓存委托）。
        /// <para>
        /// <b>为什么不用 <c>Activator.CreateInstance</c></b>：那要求实体有<b>无参构造</b>，
        /// 于是产生一个荒谬的行为反转 —— 同一个实体<b>不订阅</b>审计时 <c>Insert</c> 完全正常
        /// （写入只读属性、根本不需要构造），一旦 <c>db.Aop.AuditValue += …</c> 就抛
        /// <c>MissingMethodException</c>，而且报文完全没提审计。
        /// 「加了观测就写不进去」不是可接受的取舍。
        /// </para>
        /// <para>
        /// <c>MemberwiseClone</c> 直接复制字段、不跑构造函数，因此对
        /// <b>只有带参构造</b> / <b>init-only 属性</b> / <b>record</b> 都成立。
        /// 委托只建一次（静态 readonly），逐行克隆没有反射开销。
        /// </para>
        /// </summary>
        private static readonly Func<object, object> ShallowClone = CreateShallowClone();

        private static Func<object, object> CreateShallowClone()
        {
            MethodInfo method = typeof(object).GetMethod(
                "MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

            return (Func<object, object>)Delegate.CreateDelegate(typeof(Func<object, object>), method);
        }

        /// <summary>
        /// 按值审计结果克隆一批行；无订阅者时返回 <c>null</c>。
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="context">上下文（取 <c>Aop</c>）。</param>
        /// <param name="kind">语句类别（Insert / Update）。</param>
        /// <param name="table">实体元数据。</param>
        /// <param name="slot">表位（决定表身份与临时表标记）；可为 null。</param>
        /// <param name="auditColumns">需要逐格审计的列（UPDATE = SET 列；INSERT = 插入列）。</param>
        /// <param name="rows">原始实体行。</param>
        /// <returns>审计后的克隆行；无订阅者或空集合时为 <c>null</c>。</returns>
        internal static IList<object> CloneWithAudit<T>(
            WaahDBLContext context,
            AopAuditKind kind,
            TableInfo table,
            TableSlot slot,
            IList<ColumnInfo> auditColumns,
            IList<T> rows) where T : class
        {
            if (rows == null || rows.Count == 0 || auditColumns == null)
            {
                return null;
            }

            AuditValueBinder binder = AuditValueBinder.Create(context, kind, table, slot);
            if (!binder.IsActive)
            {
                return null;
            }

            List<object> clones = new List<object>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                T source = rows[i];

                // 浅拷字段、不跑构造函数：对「只有带参构造 / init-only / record」都成立（见 ShallowClone）。
                T clone = (T)ShallowClone(source);

                // ① 先把**所有映射列**原样搬过去：通道真正需要的列集合（UPDATE 是 keys ∪ set，
                //    INSERT 是插入列）随通道与表位变化，在这里判断容易漏；整体复制最稳。
                //    （多搬几列对 staging 无影响 —— 它只读自己那几列。）
                for (int c = 0; c < table.Columns.Count; c++)
                {
                    ColumnInfo column = table.Columns[c];
                    column.Property.SetValue(clone, column.Property.GetValue(source, null), null);
                }

                // ② 再逐格审计，结果只写进克隆。
                //    entity 传**原始实体**（不是克隆）：与 L2 分支一致，处理器看到的 `e.Entity` 始终是调用方那一个。
                for (int c = 0; c < auditColumns.Count; c++)
                {
                    ColumnInfo column = auditColumns[c];
                    object original = column.Property.GetValue(source, null);
                    object audited = binder.Apply(column, source, i, original);
                    column.Property.SetValue(clone, audited, null);
                }

                clones.Add(clone);
            }

            return clones;
        }
    }
}
