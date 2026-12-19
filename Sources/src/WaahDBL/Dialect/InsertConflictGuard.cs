using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// INSERT「无键冲突即跳过」（<c>InsertBuilder.IgnoreConflicts()</c>，D392）的能力门禁。
    /// <para>
    /// 前提：冲突行「不插入、不报错」要能用<b>无冲突目标</b>的写法表达出来 ——
    /// 即不用告诉数据库「拿哪几列去比」，只要撞上任何唯一约束就跳过。
    /// 五家只有三种落法：
    /// </para>
    /// <list type="bullet">
    /// <item>PostgreSQL / SQLite：<c>ON CONFLICT DO NOTHING</c>（无冲突目标 = 任意唯一/排他约束冲突）。</item>
    /// <item>MySQL：<c>ON DUPLICATE KEY UPDATE 首列 = 表.首列</c>（值不变的空操作 UPDATE；
    /// 不用 <c>INSERT IGNORE</c>，理由见 D136）。</item>
    /// <item>SQL Server / Oracle：<b>没有</b>无键形态 —— 它们的冲突跳过只能走
    /// <c>MERGE … ON &lt;键&gt;</c>，而 <c>ON</c> 必须给出匹配键。故能力位为 false，这里构建期否决，
    /// 并引导到 Upsert 的 <c>.DoNothing()</c>（它自带冲突键来源：显式 <c>.On(…)</c> 或主键推断）。</item>
    /// </list>
    /// <para>
    /// 与 <c>UpsertCapabilityGuard</c> 同构的「纯判断」：只读能力位，不匹配方言名字符串；
    /// 默认 false 的 fail-closed 语义保证新方言忘配时被拒而不是渲染非法 SQL。
    /// </para>
    /// </summary>
    internal static class InsertConflictGuard
    {
        /// <summary>被否决的能力名（<see cref="NotSupportedException.Feature"/> 的取值）。</summary>
        internal const string Feature = "INSERT.IgnoreConflicts";

        /// <summary>
        /// 校验当前方言能否表达「无键冲突即跳过」；不能则抛 <see cref="NotSupportedException"/>。
        /// </summary>
        /// <param name="dialect">当前方言（只读 <c>Capabilities</c>）。</param>
        /// <exception cref="NotSupportedException">能力位 <c>SupportsKeylessConflictSkip = false</c>。</exception>
        internal static void EnsureKeylessSupported(IDialect dialect)
        {
            if (!dialect.Capabilities.SupportsKeylessConflictSkip)
            {
                throw new NotSupportedException(
                    "方言 " + dialect.Name + " 无法表达「INSERT 无键冲突即跳过」"
                    + "（能力位 SupportsKeylessConflictSkip = false）：该方言的冲突跳过只能走 MERGE，"
                    + "而 MERGE 的 ON 必须给出匹配键，无键定位不了要跳过哪一行。"
                    + "两条出路：① 按主键/唯一键跳过冲突请改用 db.Upsert<T>().Values(...).DoNothing()"
                    + "（冲突键可用 .On(...) 显式声明，语义即「冲突行不碰、新行照插」）；"
                    + "② 或先按唯一键查询已有行，只插入缺失的那些。",
                    Feature,
                    dialect.Name,
                    null);
            }
        }
    }
}
