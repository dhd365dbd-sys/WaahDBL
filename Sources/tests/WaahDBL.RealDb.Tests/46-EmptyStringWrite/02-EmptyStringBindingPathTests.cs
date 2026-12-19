using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.EmptyStringWrite
{
    /// <summary>
    /// <b>空串门禁在 Oracle 真库上的两条「出库路径」</b>（B22 / B23，D313）。
    /// <para>
    /// 这些断言<b>期待抛异常</b>，所以不会真的写数据 —— 但它们必须在<b>真 Oracle</b> 上跑：
    /// 门禁的判据是方言能力位（<c>SupportsEmptyString = false</c>），
    /// 只有真实方言实例才能证明「这道门在这家方言上确实是关的」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class EmptyStringBindingPathTests
    {
        private const string Feature = "空字符串写入";

        /// <summary>
        /// <b>B22：Ado 通道传空串参数 ⇒ 构建期拒绝，一条 SQL 都不发</b>。
        /// <para>
        /// 修前的行为：SQL 发出去、Oracle 把 <c>''</c> 存成 NULL、读回来是 NULL，全程不报错。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Ado通道_空串参数_拒绝()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.ExecuteNonQuery(
                        "BEGIN NULL; END;",
                        ParameterSpec.Input("p", ""));
                });

                Assert.Equal(Feature, ex.Feature);
                Assert.Contains("Oracle", ex.Message);
            }
        }

        /// <summary>
        /// <b>B23：审计处理器把值改写成 <c>""</c> ⇒ 拒绝</b>（脱敏 / 打码的典型写法）。
        /// <para>
        /// 用真的 <c>smoke_customer</c> 表 + <c>Insert</c> 路径：审计在
        /// <c>AuditValueBinder.Apply</c> 里把 <c>name</c> 改成 <c>""</c>，
        /// 修前会静默落库成 NULL。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void 审计改写为空串_拒绝()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                RealDbJoinScratch.Recreate(DbEngine.Oracle, db);

                try
                {
                    db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                    {
                        if (e.Column.ColumnName == "name")
                        {
                            e.NewValue = "";
                        }
                    };

                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.InsertInto<Customer>()
                            .Values(new Customer { Name = "Zoe", City = "X" })
                            .Execute();
                    });

                    Assert.Equal(Feature, ex.Feature);
                }
                finally
                {
                    RealDbJoinScratch.Drop(DbEngine.Oracle, db);
                }
            }
        }
    }
}
