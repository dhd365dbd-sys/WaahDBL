using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 锁提示的方言翻译钩子（主计划 §4.15；定义全文见 V50B-LockType-Definition §5）。
    /// <para>
    /// 锁提示的两种形态差异太大，无法收敛到 IDialect 纯函数：
    /// ① NoLock 与 SQL Server 的 ForUpdate 是<b>表级</b>提示（贴表引用 <c>WITH (…)</c>）；
    /// ② PG/MySQL/Oracle 的 ForUpdate 是<b>语句级</b>子句（SELECT 末尾 <c>FOR UPDATE [OF …]</c>）。
    /// 因此拆成独立接口，按能力标志门控 + <c>as</c> 转型取用。
    /// </para>
    /// <para>
    /// ★ <b>不实现本接口的方言 = 不支持锁 ⇒ 一律不渲染</b>（如 SQLite）。调用方遇到 <c>as</c> 转型失败
    /// 必须静默跳过，不得抛 —— 见 V50B §4 二态表（省略方向恒为「更紧」）。
    /// </para>
    /// </summary>
    public interface ILockDialect
    {
        /// <summary>
        /// 渲染表级锁提示（贴表引用后）。返回含前导空格的片段，可为空字符串（无提示 / 本方言不渲染）。
        /// <para>
        /// SQL Server：<c> WITH (NOLOCK)</c>，或 <c> WITH (UPDLOCK, ROWLOCK)</c>
        /// （<c>ForUpdateNoWait</c> 追加 <c>NOWAIT</c>、<c>ForUpdateSkipLocked</c> 换 <c>READPAST</c>）；
        /// PG/MySQL/Oracle：空串（其 ForUpdate 走语句级）。
        /// </para>
        /// </summary>
        /// <param name="lockType">锁类型。</param>
        /// <returns>表级提示片段（含前导空格），无提示返回空串。</returns>
        string RenderTableLockHint(LockType lockType);

        /// <summary>
        /// 渲染语句级锁子句（ForUpdate 挂在 SELECT 末尾）。返回含前导空格的片段，可为空。
        /// <para>
        /// ★ <b>V52 A2：整条语句只调用一次</b>，多目标由方言内部 join 成<b>一条</b>子句。
        /// 此前是"逐别名各调一次、每次返回完整子句"，两个别名就产出
        /// <c>FOR UPDATE FOR UPDATE</c>（Oracle 上直接 ORA-00933；PG/MySQL 同样非法）。
        /// </para>
        /// <para>
        /// SQL Server：空串（ForUpdate 已在表级表达）；
        /// PG/MySQL：<c> FOR UPDATE [OF "a", "b"]</c> —— 取<b>表别名</b>；
        /// Oracle：<c> FOR UPDATE [OF "a"."Id", "b"."X"]</c> —— 取<b>别名 + 该表真实列名</b>（V52 A3，
        /// 官方原文「you must specify an actual column name」，示例即 <c>FOR UPDATE OF e.salary</c>）；
        /// <c>ForUpdateNoWait</c> 追加 <c> NOWAIT</c>、<c>ForUpdateSkipLocked</c> 追加 <c> SKIP LOCKED</c>。
        /// </para>
        /// </summary>
        /// <param name="lockType">锁类型（决定等待策略修饰）。</param>
        /// <param name="targets">
        /// 锁目标列表（别名 + 该表真实列名）。列表为空、或所有别名都是空串 ⇒ 渲染裸 <c>FOR UPDATE</c>
        /// （语义 = 锁全部表，与"用户没点名任何表"一致）。
        /// </param>
        /// <returns>语句级锁子句片段（含前导空格），无子句返回空串。</returns>
        string RenderForUpdateClause(LockType lockType, IList<LockTarget> targets);
    }
}
