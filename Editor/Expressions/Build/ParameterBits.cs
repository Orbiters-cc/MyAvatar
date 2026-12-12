using VRC.SDK3.Avatars.ScriptableObjects;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// The synced bits a parameter type costs, as VRChat counts them. SDK 3.10.6 and newer say it with
    /// Parameter.GetBitWidthByType (TypeCost is obsolete there and before: a compile warning in every project); older SDKs
    /// only have TypeCost.
    /// </summary>
    internal static class ParameterBits
    {
        public static int Of(VRCExpressionParameters.ValueType type)
        {
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
            return new VRCExpressionParameters.Parameter { valueType = type }.GetBitWidthByType();
#else
#pragma warning disable CS0618
            return VRCExpressionParameters.TypeCost(type);
#pragma warning restore CS0618
#endif
        }
    }
}
