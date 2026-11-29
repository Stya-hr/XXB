using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace XXB.Windows.Inference;

public sealed class OnnxModel : IDisposable
{
    private readonly InferenceSession session;
    private readonly string input;

    public OnnxModel(string path, bool directMl = false)
    {
        using var options = new SessionOptions
        {
            IntraOpNumThreads = 1,
            InterOpNumThreads = 1,
            EnableMemoryPattern = !directMl,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
        };
        if (directMl)
            AppendDirectMl(options);
        session = new InferenceSession(path, options);
        input = session.InputNames[0];
    }

    public int[] InputDimensions => session.InputMetadata[input].Dimensions;
    public IReadOnlyDictionary<string, string> Metadata => session.ModelMetadata.CustomMetadataMap;

    private static void AppendDirectMl(SessionOptions options)
    {
        OnnxRuntimeException? firstError = null;
        // A virtual display adapter can occupy index zero on a remote desktop.
        for (var device = 0; device < 8; device++)
        {
            try
            {
                options.AppendExecutionProvider_DML(device);
                return;
            }
            catch (OnnxRuntimeException error)
            {
                firstError ??= error;
            }
        }
        throw new InvalidOperationException("未找到可用的 DirectML 适配器。", firstError);
    }

    public Tensor<float> Run(float[] data, int height, int width) => RunOutputs(data, height, width, firstOnly: true)[0];

    public Tensor<float>[] RunOutputs(float[] data, int height, int width, bool firstOnly = false)
    {
        using var result = session.Run([NamedOnnxValue.CreateFromTensor(input, new DenseTensor<float>(data, [1, 3, height, width]))]);
        return (firstOnly ? result.Take(1) : result).Select(Copy).ToArray();
    }

    private static Tensor<float> Copy(DisposableNamedOnnxValue output)
    {
        if (output.AsTensor<float>() is { } scores)
            return new DenseTensor<float>(scores.ToArray(), scores.Dimensions);
        if (output.AsTensor<byte>() is { } mask)
            return new DenseTensor<float>(mask.Select(value => value == 0 ? 0f : 1f).ToArray(), mask.Dimensions);
        throw new InvalidOperationException($"模型输出 {output.Name} 的张量类型不受支持。");
    }

    public void Dispose() => session.Dispose();
}
