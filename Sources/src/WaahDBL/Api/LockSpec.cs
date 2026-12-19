namespace WaahDBL
{
    /// <summary>
    /// 一条锁配置（别名 + 锁类型），供 <c>Lock(params LockSpec[])</c> 批量形态使用（主计划 §4.15.1）。
    /// <para>
    /// 不用元组是因为项目锁定 C# 6.0（LangVersion=6.0），元组是 C# 7.0 特性。
    /// </para>
    /// </summary>
    public struct LockSpec
    {
        /// <summary>表别名。</summary>
        public string Alias;

        /// <summary>锁类型。</summary>
        public LockType LockType;

        /// <summary>
        /// 构造一条锁配置。
        /// </summary>
        /// <param name="alias">表别名。</param>
        /// <param name="lockType">锁类型。</param>
        public LockSpec(string alias, LockType lockType)
        {
            Alias = alias;
            LockType = lockType;
        }
    }
}
