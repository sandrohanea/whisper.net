// Licensed under the MIT license: https://opensource.org/licenses/MIT

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Whisper.net.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RuntimePackageAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Missing = new(
        "WN1001", "Missing Whisper.net backend package",
        "Missing {0} backend for RuntimeLibrary.{1}. Add the '{2}' NuGet package or use WithCustomRuntime for your own build.",
        "Configuration", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Missing];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        if (call.TargetMethod.Name != "WithRuntime"
            || call.TargetMethod.ContainingType.ToDisplayString() != "Whisper.net.WhisperFactory")
        {
            return;
        }

        // Check explicit constants only. A host may supply its preferences at execution time.
        var properties = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        foreach (var argument in call.Arguments)
        {
            if (argument.Value is not IArrayCreationOperation { Initializer: { } initializer })
            {
                continue;
            }

            foreach (var element in initializer.ElementValues)
            {
                if (element is not IFieldReferenceOperation field)
                {
                    continue;
                }

                var name = field.Field.Name;
                var (backend, property, package) = name switch
                {
                    "Vulkan" => ("Vulkan", "Vulkan", "Whisper.net.Backend.Vulkan"),
                    "Cuda" => ("CUDA 13", "Cuda13", "Whisper.net.Backend.Cuda13"),
                    "Cuda12" => ("CUDA 12", "Cuda12", "Whisper.net.Backend.Cuda12"),
                    "Metal" => ("Metal", "Dynamic", "Whisper.net.Runtime.Dynamic"),
                    "Cpu" => ("CPU", "Dynamic", "Whisper.net.Runtime.Dynamic"),
                    "CpuNoAvx" => ("CPU (no AVX)", "Dynamic", "Whisper.net.Runtime.Dynamic"),
                    _ => (null, null, null)
                };
                if (property != null && (!properties.TryGetValue("build_property.WhisperNet" + property, out var value)
                    || !string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Missing, element.Syntax.GetLocation(), backend, name, package));
                }
            }
        }
    }
}
