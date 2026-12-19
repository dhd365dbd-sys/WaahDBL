using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Setup
{
    /// <summary>
    /// <b>环境前置</b>：库指纹。放在测试树最前面，不是因为它是个「知识点」，
    /// 而是因为真库测试最隐蔽的失败模式是<b>连错库</b> —— 不报错，只是行数不一样，
    /// 于是几十条断言一起红，还看不出根因。
    /// <para>
    /// 现在校验的是<b>测试自建的那套东西</b>：四张 <c>smoke_*</c> 表能建、种子能写、值能读回
    /// （行数 12 / 12 / 12 / 24）—— 不再依赖任何第三方示例库的数据集。
    /// 这条通过之后，后面所有用例的失败都只可能是 ORM 的问题。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class FingerprintTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 环境自检_自建表与种子(DbEngine engine)
        {
            RealDbTargets.AssertFingerprint(engine);
        }
    }
}
