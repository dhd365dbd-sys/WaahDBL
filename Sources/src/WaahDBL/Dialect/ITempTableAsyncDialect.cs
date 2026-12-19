using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>临时表存在性探测的异步版</b>（P40）。
    /// <para>
    /// <b>为什么不直接写进 <see cref="ITempTableDialect"/></b>：那是个<b>公开接口</b>，
    /// 给它加成员等于让所有第三方实现当场编译不过（C# 6 没有默认接口方法）。
    /// 这里沿用本库既有的「能力接口」手法（<see cref="IStatementParameterLimitDialect"/> /
    /// <see cref="IBulkInsertAsyncDialect"/> 都是这么做的）：单独一个可选接口，
    /// 实现了就走异步、没实现就<b>明确拒绝</b>而不是偷偷做同步阻塞。
    /// </para>
    /// <para>
    /// <b>为什么必须有真异步版</b>：<see cref="ITempTableDialect.TempTableExists"/> 是同步的
    /// （内部 <c>ExecuteScalar</c>）。在 async 流程里调它就是在异步方法里做同步 IO ——
    /// 本库把这种写法视为缺陷（D230：「签名是 async、行为是 sync」），所以宁可没有入口，
    /// 也不提供一个假的异步外壳。
    /// </para>
    /// <para>
    /// <b>判据必须与同步版逐字一致</b>（五家各不相同，见各 provider 的
    /// <c>TempTableExists</c> 注释）：尤其 MySQL 认的是 <c>SHOW CREATE TABLE</c> 输出里有没有
    /// <c>TEMPORARY</c> —— 不能退化成「这个名字能不能解析」，那样「临时表已删、同名实体表还在」
    /// 这个最危险的情形会被判成「还在」。
    /// </para>
    /// </summary>
    public interface ITempTableAsyncDialect
    {
        /// <summary>
        /// 临时表<b>此刻</b>还在不在（只读、一条元数据查询，表不存在时返回 <c>false</c> 而不抛）。
        /// </summary>
        /// <param name="connection">已打开的连接（临时表只存在于该会话上）。</param>
        /// <param name="mappedName">方言映射后的裸名（<c>#hot</c> / <c>TMP_X_AB12CD34</c> / <c>tmp_1</c>）。</param>
        /// <param name="schema">schema 限定（可为 null，由核心层按方言给出）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>还在为 <c>true</c>。</returns>
        Task<bool> TempTableExistsAsync(
            DbConnection connection, string mappedName, string schema, CancellationToken cancellationToken);
    }
}
