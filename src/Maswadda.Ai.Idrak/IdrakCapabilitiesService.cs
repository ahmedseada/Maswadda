using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Reports whether local AI can run here: AI is on and a chat model is installed. The check looks through the model folders
/// and has Idrak open the chat model, so it runs in the background and the window gets the last answer.
/// </summary>
public sealed class IdrakCapabilitiesService : IAiCapabilities, IDisposable
{
    private readonly IAiFeatureReadinessPort _readiness;
    private readonly ILogger<IdrakCapabilitiesService> _logger;
    private readonly Lock _lock = new();
    private Task? _checking;
    private bool _isStale = true;
    private volatile bool _isConfigured;

    public IdrakCapabilitiesService(IAiFeatureReadinessPort readiness, ILogger<IdrakCapabilitiesService> logger)
    {
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _readiness.ReadinessChanged += OnReadinessChanged;
    }

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public bool IsConfigured
    {
        get
        {
            CheckIfStale();
            return _isConfigured;
        }
    }

    /// <inheritdoc />
    public string ProviderName => "Idrak (Local AI)";

    private void OnReadinessChanged()
    {
        lock (_lock)
        {
            _isStale = true;
        }

        CheckIfStale();
    }

    private void CheckIfStale()
    {
        lock (_lock)
        {
            if (_isStale)
            {
                _checking ??= Task.Run(Check);
            }
        }
    }

    private void Check()
    {
        while (true)
        {
            lock (_lock)
            {
                if (!_isStale)
                {
                    _checking = null;
                    return;
                }

                _isStale = false;
            }

            bool can = false;
            try
            {
                can = _readiness.Check(AiFeatureId.Summarize).CanRun;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Could not check whether a chat model can run.");
            }

            if (can != _isConfigured)
            {
                _isConfigured = can;
                Changed?.Invoke();
            }
        }
    }

    public void Dispose() => _readiness.ReadinessChanged -= OnReadinessChanged;
}
