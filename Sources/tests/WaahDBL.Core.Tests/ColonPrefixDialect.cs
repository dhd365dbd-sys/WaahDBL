namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 参数前缀为 <c>:</c> 的测试方言（模拟 Oracle）—— 用来测
    /// <c>NativeSql.TranslatePlaceholders</c> 的「只翻占位符、不碰字面量」（P37）。
    /// </summary>
    internal sealed class ColonPrefixDialect : TestDialect
    {
        public override string ParameterPrefix
        {
            get { return ":"; }
        }
    }
}
