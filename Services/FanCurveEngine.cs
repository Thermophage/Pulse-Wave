using PulseRig.Models;

namespace PulseRig.Services;

/// <summary>
/// Evaluates active fan rules (Auto, Manual, or Piecewise-Linear Curve with hysteresis and ramp smoothing).
/// </summary>
public sealed class FanCurveEngine
{
    private sealed class FanRuntimeState
    {
        public double EffectiveTemp;
        public double? LastAppliedPercent;
        public string LastMode = "Auto";
    }

    private readonly Dictionary<string, FanRuntimeState> _state = new(StringComparer.OrdinalIgnoreCase);

    public void ApplyRules(HardwareMonitorService hw, ProfileConfig profile, SystemTelemetrySnapshot snapshot)
    {
        var sensorLookup = snapshot.Sensors
            .Where(s => s.Value.HasValue)
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value!.Value, StringComparer.OrdinalIgnoreCase);

        foreach (var fan in snapshot.Fans)
        {
            if (!profile.FanRules.TryGetValue(fan.ControlId, out var rule))
                continue;

            var st = _state.TryGetValue(fan.ControlId, out var existing)
                ? existing
                : (_state[fan.ControlId] = new FanRuntimeState());

            switch (rule.Mode)
            {
                case "Auto":
                    if (st.LastMode != "Auto")
                    {
                        hw.SetFanAuto(fan.ControlId);
                        st.LastAppliedPercent = null;
                        st.LastMode = "Auto";
                    }
                    break;

                case "Manual":
                    var targetManual = Math.Clamp(rule.ManualPercent, fan.MinPercent, fan.MaxPercent);
                    hw.SetFanPercent(fan.ControlId, targetManual);
                    st.LastAppliedPercent = targetManual;
                    st.LastMode = "Manual";
                    break;

                case "Curve":
                    if (!TryGetTriggerTemp(rule, sensorLookup, out var rawTemp))
                        break;

                    // Apply hysteresis when cooling down so minor 1°C fluctuations don't oscillate RPM.
                    if (st.LastMode != "Curve")
                    {
                        st.EffectiveTemp = rawTemp;
                    }
                    else if (rawTemp >= st.EffectiveTemp)
                    {
                        st.EffectiveTemp = rawTemp;
                    }
                    else if (rawTemp <= st.EffectiveTemp - Math.Max(0, rule.HysteresisC))
                    {
                        st.EffectiveTemp = rawTemp;
                    }

                    var target = EvaluateCurve(rule.Points, st.EffectiveTemp);
                    target = Math.Clamp(target, fan.MinPercent, fan.MaxPercent);

                    if (st.LastAppliedPercent.HasValue && rule.RampStepPercent > 0)
                    {
                        var prev = st.LastAppliedPercent.Value;
                        var maxStep = Math.Max(1.0, rule.RampStepPercent);
                        if (Math.Abs(target - prev) > maxStep)
                        {
                            target = target > prev ? prev + maxStep : prev - maxStep;
                        }
                    }

                    hw.SetFanPercent(fan.ControlId, target);
                    st.LastAppliedPercent = target;
                    st.LastMode = "Curve";
                    break;
            }
        }
    }

    public void ResetState() => _state.Clear();

    private static bool TryGetTriggerTemp(FanRuleConfig rule, Dictionary<string, double> sensors, out double temp)
    {
        var hasPrimary = sensors.TryGetValue(rule.SourceSensorId, out var t1);
        var hasSecondary = !string.IsNullOrWhiteSpace(rule.SecondarySensorId) &&
                           sensors.TryGetValue(rule.SecondarySensorId, out var t2);

        if (hasPrimary && hasSecondary)
        {
            temp = Math.Max(t1, sensors[rule.SecondarySensorId!]);
            return true;
        }
        if (hasPrimary)
        {
            temp = t1;
            return true;
        }
        if (hasSecondary)
        {
            temp = sensors[rule.SecondarySensorId!];
            return true;
        }
        temp = 0;
        return false;
    }

    public static double EvaluateCurve(List<CurvePoint> points, double temp)
    {
        if (points.Count == 0) return 50;
        var sorted = points.OrderBy(p => p.Temp).ToList();
        if (temp <= sorted[0].Temp) return sorted[0].Percent;
        if (temp >= sorted[^1].Temp) return sorted[^1].Percent;

        for (int i = 0; i < sorted.Count - 1; i++)
        {
            var a = sorted[i];
            var b = sorted[i + 1];
            if (temp >= a.Temp && temp <= b.Temp)
            {
                var span = Math.Max(0.001, b.Temp - a.Temp);
                var t = (temp - a.Temp) / span;
                return a.Percent + t * (b.Percent - a.Percent);
            }
        }
        return sorted[^1].Percent;
    }
}
