using System;

namespace ModTheDice.Modding
{
    /// <summary>
    /// Marks a class with a static initializer method to be invoked by ModManager during startup,
    /// mirroring Slay the Spire 2's [ModInitializer("MethodName")] design.
    /// The target method may take 0 parameters or 1 parameter of type ModContext.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class ModInitializerAttribute : Attribute
    {
        public string MethodName { get; }

        public ModInitializerAttribute(string methodName = "Initialize")
        {
            MethodName = string.IsNullOrWhiteSpace(methodName) ? "Initialize" : methodName;
        }
    }
}
