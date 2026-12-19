using System.Collections.Generic;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// 外键的引用动作（<c>ON DELETE</c> / <c>ON UPDATE</c>）。
    /// <para>
    /// 只收三家及以上一致的三种：不写（数据库默认，通常等价于 NO ACTION）、
    /// <c>CASCADE</c>、<c>SET NULL</c>。<c>RESTRICT</c> / <c>NO ACTION</c> 刻意不提供 ——
    /// 各库默认值不同，显式写反而会引入方言差异。
    /// </para>
    /// <para>
    /// <b>同一枚举给两个位置用</b>（D377）：<c>ON DELETE</c> 五家都有，
    /// <c>ON UPDATE</c> <b>Oracle 没有这个子句</b>（只有 <c>ON DELETE CASCADE | SET NULL</c>），
    /// 所以「动作取值合法」与「这家支不支持 ON UPDATE」是两件事，后者由渲染器判。
    /// </para>
    /// </summary>
    public enum DdlReferentialAction
    {
        /// <summary>不写该子句（数据库默认行为）。</summary>
        None = 0,

        /// <summary><c>CASCADE</c>。</summary>
        Cascade,

        /// <summary><c>SET NULL</c>（引用列必须可空）。</summary>
        SetNull
    }

    /// <summary>
    /// 外键的<b>延迟检查属性</b>（D389）。
    /// <para>
    /// <b>只有三家有</b>：PostgreSQL / Oracle / SQLite 的 <c>DEFERRABLE</c> 语法；
    /// SQL Server 与 MySQL <b>整个语法里没有这个关键字</b>（真库探针 2026-12-16 实测：两家都是纯语法错，
    /// SS 102 / MySQL 1064），所以那两家的渲染器<b>直接抛</b> <c>DDL.DEFERRABLE</c>。
    /// </para>
    /// <para>
    /// <b>不提供 <c>NOT DEFERRABLE</c> 取值</b>：它是三家（以及其余两家的隐含行为）的默认值，
    /// 写出来与 <see cref="Default"/> 不写在真库里效果相同（探针实测：Oracle 目录
    /// <c>DEFERRABLE='NOT DEFERRABLE'/DEFERRED='IMMEDIATE'</c>、PG <c>condeferrable=false</c>）。
    /// </para>
    /// <para>
    /// <b>和会话级「关闭外键检查」是两件事</b>：可延迟只把<b>检查时机</b>推到提交 / 显式 <c>SET CONSTRAINTS</c>，
    /// 检查本身仍然做；关闭检查（D388 的 <c>DisableSessionForeignKeyChecks</c> / 表级开关）
    /// 是根本不查。别拿关闭检查代替可延迟。
    /// </para>
    /// </summary>
    public enum DdlConstraintDeferral
    {
        /// <summary>不写该子句：约束<b>不可延迟</b>（每条语句末立即检查；五家默认）。</summary>
        Default = 0,

        /// <summary><c>DEFERRABLE INITIALLY IMMEDIATE</c>：可延迟，但语句末就检查（可在事务内用 <c>SET CONSTRAINTS … DEFERRED</c> 临时改）。</summary>
        Immediate,

        /// <summary><c>DEFERRABLE INITIALLY DEFERRED</c>：可延迟，<b>事务提交时</b>才检查。</summary>
        Deferred
    }

    /// <summary>
    /// 建表时内联的外键（D364）。
    /// <para>
    /// <b>两个用途</b>：① 放进 <see cref="DdlTable.ForeignKeys"/> 随建表一起声明；
    /// ② 作为 <c>db.Ddl.AddForeignKey</c> / <c>db.Ddl.Script.AddForeignKey</c> 的入参，
    /// 给已有表事后加（D373，SQLite 构建期否决）。
    /// </para>
    /// </summary>
    public sealed class DdlForeignKey
    {
        /// <summary>约束名（裸名）。null / 空 = 由方言生成 <c>FK_表名_首列名</c>。</summary>
        public string Name { get; set; }

        /// <summary>本表参与外键的列名（裸名）。</summary>
        public IList<string> Columns { get; set; }

        /// <summary>被引用表名（裸名）。</summary>
        public string ReferencedTable { get; set; }

        /// <summary>被引用表的 schema，可为 null。</summary>
        public string ReferencedSchema { get; set; }

        /// <summary>被引用表的列名（裸名，顺序与 <see cref="Columns"/> 一一对应）。</summary>
        public IList<string> ReferencedColumns { get; set; }

        /// <summary>删除被引用行时的行为。</summary>
        public DdlReferentialAction OnDelete { get; set; }

        /// <summary>
        /// 修改被引用行的键值时的行为（D377）。默认 <see cref="DdlReferentialAction.None"/>。
        /// <para>
        /// <b>Oracle 没有 <c>ON UPDATE</c> 子句</b>（引用动作只支持
        /// <c>ON DELETE CASCADE | SET NULL</c>）⇒ 在 Oracle 上给非 <c>None</c> 值
        /// <b>构建期抛</b>，不静默丢掉（丢了就等于配了 <c>NO ACTION</c>，业务上完全是另一回事）。
        /// </para>
        /// <para>
        /// <c>SET NULL</c> 要求本表的外键列可空 —— 与 <see cref="OnDelete"/> 同一前提，
        /// 本库不预检（那是列定义的事实，数据库自己会拒）。
        /// </para>
        /// </summary>
        public DdlReferentialAction OnUpdate { get; set; }

        /// <summary>
        /// 延迟检查属性（D389）。默认 <see cref="DdlConstraintDeferral.Default"/>（不写子句，即时检查）。
        /// <para>
        /// <b>只有 PostgreSQL / Oracle / SQLite 兑现</b>（渲染在 <c>ON DELETE</c> / <c>ON UPDATE</c> 之后）；
        /// SQL Server / MySQL 没有 <c>DEFERRABLE</c> 语法 ⇒ 非 <see cref="DdlConstraintDeferral.Default"/>
        /// 在<b>构建期抛</b> <c>DDL.DEFERRABLE</c>，不降级成「当没写」。
        /// </para>
        /// <para>
        /// <b>SQLite 的语法限制</b>：只接受 <c>DEFERRABLE [INITIALLY IMMEDIATE | INITIALLY DEFERRED]</c>，
        /// 单写 <c>INITIALLY …</c> 是语法错（真库实测；Oracle / PG 接受并把 <c>INITIALLY DEFERRED</c>
        /// 隐式当成可延迟）。本库两种取值都渲染成带 <c>DEFERRABLE</c> 的完整写法，三家通用。
        /// </para>
        /// <para>
        /// <b>读侧 <see cref="TableForeignKey"/> 暂无对应字段</b>：目录里 PG 的
        /// <c>pg_constraint.condeferrable/condeferred</c>、Oracle 的 <c>all_constraints.deferrable/deferred</c>
        /// 读得到，但 SQLite 的 <c>PRAGMA foreign_key_list</c> 不报 —— 未做，已记为欠账。
        /// </para>
        /// </summary>
        public DdlConstraintDeferral Deferral { get; set; }
    }
}
