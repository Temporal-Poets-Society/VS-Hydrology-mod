using System;

namespace Hydrology.Rules
{
    /// <summary>A feature's breaker as the release driver sees it; its own file, so the breaker does not depend on the driver.</summary>
    public interface IFaults { bool Off { get; } void Fault(Exception e); }
}
