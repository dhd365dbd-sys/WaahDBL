using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>临时表残留清理能力</b>（可选接口）：方言的临时表是不是「会话结束就消失」。
    /// <para>
    /// <b>只有 Oracle 需要实现它</b>：GTT 是 schema 里的<b>持久对象</b>，会话结束时只清数据、
    /// <b>不删表</b>，所以进程崩溃 / 连接被强杀之后会留下 <c>TMP_*</c> 残表。
    /// 其余四家的临时表是会话级的（SQL Server <c>#t</c>、MySQL / PG / SQLite 的临时表），
    /// 连接一断数据库自己就清了 —— 对它们来说「清理残留」这件事<b>不存在</b>，
    /// 因此不实现本接口，核心层的 <c>DropOrphanTempTables</c> 会直接返回 0。
    /// </para>
    /// <para>
    /// 做成<b>可选接口</b>而不是往 <see cref="ITempTableDialect"/> 里塞两个「永远返回空」
    /// 的方法：那会让「不支持」和「支持但没有残留」长得一样，读代码的人分不清。
    /// </para>
    /// </summary>
    public interface ITempTableOrphanCleanupDialect
    {
        /// <summary>
        /// 列出<b>可能是残留</b>的临时表名（只认本框架映射出来的名字形态，别扫用户自己的表）。
        /// <para>
        /// 必须同时满足：① 名字前缀是本框架的临时表前缀；
        /// ② 创建时间早于 <paramref name="olderThan"/> 给出的阈值。
        /// </para>
        /// </summary>
        /// <param name="olderThan">只考虑「创建时间早于此刻减该时长」的表。</param>
        /// <returns>返回单列的查询 SQL（一列 = 裸表名）。</returns>
        string RenderListOrphanTempTables(TimeSpan olderThan);

        /// <summary>
        /// <b>尽力</b>删除一张残留表：拿不到就跳过，<b>绝不能影响别人</b>。
        /// <para>
        /// <b>⚠️ 不许先 TRUNCATE</b>（实测教训）：Oracle 上对「另一个会话正在使用」的 GTT
        /// 执行 <c>TRUNCATE</c> <b>会成功</b> —— 那会把活着的会话的数据清掉；而直接 <c>DROP</c>
        /// 会被 <c>ORA-14452</c> 挡住，什么都没发生。所以「先 TRUNCATE 再 DROP」看起来更稳，
        /// 实际是最危险的写法。
        /// </para>
        /// </summary>
        /// <param name="mappedName">裸表名（来自 <see cref="RenderListOrphanTempTables"/> 的结果）。</param>
        /// <returns>删除语句；表正在被使用时应当报错（由核心层吞掉并跳过）。</returns>
        string RenderDropOrphanTempTable(string mappedName);
    }
}
