using Autodesk.AutoCAD.Runtime;

namespace MLRepairClassificationV1;

public sealed class PluginEntry : IExtensionApplication
{
    public void Initialize()
    {
        // Commands are registered through CommandClassAttribute.
    }

    public void Terminate()
    {
    }
}
