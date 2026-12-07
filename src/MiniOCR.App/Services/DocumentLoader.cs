using System.IO;
using PDFtoImage;
using SkiaSharp;

namespace MiniOCR.App.Services;

/// <summary>
/// Represents a single rendered page or normalized image ready for preview and OCR.
/// </summary>
public sealed record DocumentPage(int PageNumber, byte[] ImageBytes, string MimeType);

/// <summary>
/// Represents a loaded image or multi-page PDF document with on-demand page rendering and bounded memory caching.
/// </summary>
public sealed class LoadedDocument : IDisposable
{
    private const int MaxCachedPdfPages = 6;
    private const int PdfRenderDpi = 200;
    private const int MaxImageLongEdgePx = 2800;
    private const int JpegEncodeQuality = 90;

    private readonly string? _pdfFilePath;
    private readonly DocumentPage? _singleImagePage;
    private readonly SemaphoreSlim _renderLock = new(1, 1);
    private readonly object _cacheSync = new();
    private readonly Dictionary<int, DocumentPage> _pageCache = new();
    private readonly LinkedList<int> _lruOrder = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private volatile bool _disposed;

    public string FileName { get; }
    public int PageCount { get; }

    private LoadedDocument(string fileName, DocumentPage singlePage)
    {
        FileName = fileName;
        PageCount = 1;
        _singleImagePage = singlePage;
    }

    private LoadedDocument(string fileName, string pdfFilePath, int pageCount, DocumentPage firstPage)
    {
        FileName = fileName;
        _pdfFilePath = pdfFilePath;
        PageCount = pageCount;
        _pageCache[0] = firstPage;
        _lruOrder.AddLast(0);
    }

    public static async Task<LoadedDocument> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("The selected file does not exist.", filePath);
        }

        var fileName = Path.GetFileName(filePath);
        var ext = Path.GetExtension(filePath);

        if (DocumentLoader.IsImageExtension(ext))
        {
            var page = await Task.Run(() => LoadAndNormalizeImage(filePath, ext, cancellationToken), cancellationToken);
            return new LoadedDocument(fileName, page);
        }

        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count;
                using (var countStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    count = Conversion.GetPageCount(countStream);
                }
                if (count <= 0)
                {
                    throw new InvalidOperationException("The PDF file contains no renderable pages.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var firstPage = RenderSinglePdfPage(stream, pageIndex: 0);
                return new LoadedDocument(fileName, filePath, count, firstPage);
            }, cancellationToken);
        }

        throw new NotSupportedException($"Unsupported file format: {ext}");
    }

    /// <summary>
    /// Gets the 0-based page, rendering on demand if not currently in the bounded LRU cache.
    /// </summary>
    public async Task<DocumentPage> GetPageAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (pageIndex < 0 || pageIndex >= PageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }

        if (_singleImagePage is not null)
        {
            return _singleImagePage;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        var effectiveToken = linkedCts.Token;

        await _renderLock.WaitAsync(effectiveToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            lock (_cacheSync)
            {
                if (_pageCache.TryGetValue(pageIndex, out var cached))
                {
                    TouchLru(pageIndex);
                    return cached;
                }
            }

            var pdfPath = _pdfFilePath!;
            var rendered = await Task.Run(() =>
            {
                effectiveToken.ThrowIfCancellationRequested();
                using var stream = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return RenderSinglePdfPage(stream, pageIndex);
            }, effectiveToken);

            lock (_cacheSync)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(LoadedDocument));
                }

                if (_pageCache.Count >= MaxCachedPdfPages && _lruOrder.First is { } oldestNode)
                {
                    _pageCache.Remove(oldestNode.Value);
                    _lruOrder.RemoveFirst();
                }

                _pageCache[pageIndex] = rendered;
                _lruOrder.AddLast(pageIndex);
            }
            return rendered;
        }
        finally
        {
            _renderLock.Release();
        }
    }

    private void TouchLru(int pageIndex)
    {
        var node = _lruOrder.Find(pageIndex);
        if (node is not null)
        {
            _lruOrder.Remove(node);
            _lruOrder.AddLast(node);
        }
    }

    private static DocumentPage RenderSinglePdfPage(Stream pdfStream, int pageIndex)
    {
        var options = new RenderOptions(Dpi: PdfRenderDpi, BackgroundColor: SKColors.White);
        using var bitmap = Conversion.ToImage(pdfStream, page: (Index)pageIndex, options: options);
        return EncodeNormalizedBitmap(bitmap, pageNumber: pageIndex + 1, fallbackMime: "image/jpeg", originalBytesIfUnchanged: null);
    }

    private static DocumentPage LoadAndNormalizeImage(string filePath, string ext, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rawBytes = File.ReadAllBytes(filePath);
        if (rawBytes.Length == 0)
        {
            throw new InvalidDataException("The image file is empty.");
        }

        using var ms = new MemoryStream(rawBytes, writable: false);
        using var codec = SKCodec.Create(ms)
            ?? throw new InvalidDataException("The selected file is not a valid or supported image.");

        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0)
        {
            throw new InvalidDataException("The image has invalid dimensions.");
        }

        var origin = codec.EncodedOrigin;
        int maxDim = Math.Max(info.Width, info.Height);
        bool needsOrientationFix = origin != SKEncodedOrigin.TopLeft && origin != SKEncodedOrigin.Default;
        bool needsDownscale = maxDim > MaxImageLongEdgePx;

        var mime = ext.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            _ => "image/jpeg"
        };

        // Keep original bytes directly when dimensions are reasonable, orientation is upright, and format is
        // natively supported by WPF BitmapImage (JPEG/PNG). WebP and BMP are normalized to JPEG via SkiaSharp.
        if (!needsOrientationFix && !needsDownscale && mime is "image/jpeg" or "image/png")
        {
            return new DocumentPage(1, rawBytes, mime);
        }

        ms.Position = 0;
        using var codecForDecode = SKCodec.Create(ms)
            ?? throw new InvalidDataException("Failed to create image decoder.");
        using var decoded = DecodeWithExifOrientation(codecForDecode);

        return EncodeNormalizedBitmap(decoded, pageNumber: 1, fallbackMime: "image/jpeg", originalBytesIfUnchanged: null);
    }

    private static SKBitmap DecodeWithExifOrientation(SKCodec codec)
    {
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var rawBitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, rawBitmap.GetPixels());
        if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
        {
            rawBitmap.Dispose();
            throw new InvalidDataException($"Failed to decode image pixels ({result}).");
        }

        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft || origin == SKEncodedOrigin.Default)
        {
            return rawBitmap;
        }

        try
        {
            bool swapDimensions = origin is SKEncodedOrigin.LeftTop
                or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom
                or SKEncodedOrigin.LeftBottom;

            int outW = swapDimensions ? rawBitmap.Height : rawBitmap.Width;
            int outH = swapDimensions ? rawBitmap.Width : rawBitmap.Height;
            var oriented = new SKBitmap(outW, outH, SKColorType.Rgba8888, SKAlphaType.Premul);

            using var canvas = new SKCanvas(oriented);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Scale(-1, 1, outW / 2f, 0);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.RotateDegrees(180, outW / 2f, outH / 2f);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Scale(1, -1, 0, outH / 2f);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.Translate(outW, 0);
                    canvas.RotateDegrees(90);
                    canvas.Scale(-1, 1, rawBitmap.Width / 2f, 0);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(outW, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Translate(0, outH);
                    canvas.RotateDegrees(270);
                    canvas.Scale(-1, 1, rawBitmap.Width / 2f, 0);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0, outH);
                    canvas.RotateDegrees(270);
                    break;
            }

            canvas.DrawBitmap(rawBitmap, 0, 0);
            return oriented;
        }
        finally
        {
            rawBitmap.Dispose();
        }
    }

    private static DocumentPage EncodeNormalizedBitmap(
        SKBitmap sourceBitmap,
        int pageNumber,
        string fallbackMime,
        byte[]? originalBytesIfUnchanged)
    {
        int width = sourceBitmap.Width;
        int height = sourceBitmap.Height;
        int longEdge = Math.Max(width, height);

        SKBitmap targetBitmap = sourceBitmap;
        bool ownsTarget = false;

        try
        {
            if (longEdge > MaxImageLongEdgePx)
            {
                double scale = (double)MaxImageLongEdgePx / longEdge;
                int newW = Math.Max(1, (int)Math.Round(width * scale));
                int newH = Math.Max(1, (int)Math.Round(height * scale));
                var resizedInfo = new SKImageInfo(newW, newH, SKColorType.Rgba8888, sourceBitmap.AlphaType);
                targetBitmap = sourceBitmap.Resize(resizedInfo, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    ?? throw new InvalidOperationException("Failed to resize high-resolution page image.");
                ownsTarget = true;
            }
            else if (originalBytesIfUnchanged is not null)
            {
                return new DocumentPage(pageNumber, originalBytesIfUnchanged, fallbackMime);
            }

            // Composite onto a white opaque surface if source contains transparency, then encode to high-quality JPEG
            // (typically 4-6x smaller than lossless PNG for scanned pages with identical OCR accuracy).
            if (targetBitmap.AlphaType != SKAlphaType.Opaque)
            {
                var opaqueBitmap = new SKBitmap(targetBitmap.Width, targetBitmap.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
                using (var canvas = new SKCanvas(opaqueBitmap))
                {
                    canvas.Clear(SKColors.White);
                    canvas.DrawBitmap(targetBitmap, 0, 0);
                }

                if (ownsTarget)
                {
                    targetBitmap.Dispose();
                }
                targetBitmap = opaqueBitmap;
                ownsTarget = true;
            }

            using var skImage = SKImage.FromBitmap(targetBitmap);
            using var encoded = skImage.Encode(SKEncodedImageFormat.Jpeg, JpegEncodeQuality)
                ?? throw new InvalidOperationException("Failed to encode document page image.");

            return new DocumentPage(pageNumber, encoded.ToArray(), "image/jpeg");
        }
        finally
        {
            if (ownsTarget)
            {
                targetBitmap.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        lock (_cacheSync)
        {
            _pageCache.Clear();
            _lruOrder.Clear();
        }
    }
}

/// <summary>
/// Helper utilities for validating and opening supported image and PDF files.
/// </summary>
public static class DocumentLoader
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp"
    };

    public static bool IsImageExtension(string? ext) =>
        !string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext);

    public static bool IsSupportedFile(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return IsImageExtension(ext) || string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public static Task<LoadedDocument> OpenDocumentAsync(string filePath, CancellationToken cancellationToken = default) =>
        LoadedDocument.OpenAsync(filePath, cancellationToken);
}
