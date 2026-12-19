using AIEngineConnectivity.Helpers;
using AIEngineConnectivity.Models;
using AIEngineConnectivity.Services;
using AIEngineConnectivity.Synthesis;
using AIEngineGateway.SpeechRecognition;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OutputCaching;
using System.Threading.Channels;

namespace AIEngineGateway.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class EngineAudioController : ControllerBase
    {
        private readonly IConversationService _conversationService;
        private readonly IStreamingTtsSessionFactory _ttsSessionFactory;
        private readonly SttSessionRegistry _sessionRegistry;
        private readonly IOutputCacheStore _outputCacheStore;
        private readonly IEngineLatch _engineLatch;
        private readonly ILogger<EngineAudioController> _logger;
        private readonly IUserService _userService;

        public EngineAudioController(IConversationService conversationService, IStreamingTtsSessionFactory ttsSessionFactory,
            SttSessionRegistry sessionRegistry, IOutputCacheStore outputCacheStore,
            IEngineLatch engineLatch, ILogger<EngineAudioController> logger, IUserService userService)
        {
            _conversationService = conversationService;
            _ttsSessionFactory = ttsSessionFactory;
            _sessionRegistry = sessionRegistry;
            _outputCacheStore = outputCacheStore;
            _engineLatch = engineLatch;
            _logger = logger;
            _userService = userService;
        }

        [HttpPost("turn")]
        public async Task ExecuteVoiceTurn([FromBody] VoiceInputRequest request, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.Prompt))
            {
                Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            if (!_sessionRegistry.TryGet(request.SessionId, out var context) || context is null)
            {
                Response.StatusCode = StatusCodes.Status404NotFound;
                await Response.WriteAsJsonAsync(new { errorMessage = "Active WebRTC voice session not found." }, cancellationToken);
                return;
            }

            var currentUserId = _userService.GetCurrentUser?.UserId;
            if (!string.IsNullOrEmpty(context.UserId) &&
                !string.Equals(context.UserId, currentUserId, StringComparison.Ordinal))
            {
                Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            Response.ContentType = "text/event-stream";
            Response.Headers.CacheControl = "no-cache";
            Response.Headers.Append("X-Accel-Buffering", "no");

            using var turnLease = await context.BeginTurnAsync(cancellationToken);
            var turnCt = turnLease.Token;
            var turnId = Guid.NewGuid();

            await using var ttsSession = await _ttsSessionFactory.CreateAsync(
                new TtsSessionOptions(turnId, request.VoiceId, TargetSampleRate: 48_000), turnCt);

            var ttsTextChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(4096)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });

            Task? audioPumpTask = null;

            try
            {
                var payload = new MessagePayload
                {
                    Content = request.Prompt,
                    Model = request.Model,
                    Provider = request.Provider
                };

                var result = await _conversationService.SendMessage(request.ConversationId, request.ProjectId, payload, turnCt);

                var metadata = _engineLatch.Serialize(new
                {
                    conversationId = result.ConversationId,
                    title = result.Title,
                    isNewConversation = result.IsNewConversation
                });
                await Response.WriteAsync($"event: metadata\ndata: {metadata}\n\n", turnCt);
                await Response.WriteAsync($"event: tts\ndata: {_engineLatch.Serialize(new { turnId, status = "speaking" })}\n\n", turnCt);
                await Response.Body.FlushAsync(turnCt);

                try
                {

                    //Waits for the channel data. consumes on background.
                    audioPumpTask = Task.Run(async () =>
                    {
                        var pcm48Stream = ttsSession.SynthesizeAsync(ttsTextChannel.Reader.ReadAllAsync(turnCt), turnCt);
                        await context.TtsSender.SendStreamAsync(pcm48Stream, turnCt);
                    }, CancellationToken.None);


                    // push the content to to the in memory channel
                    await foreach (var token in result.Stream.WithCancellation(turnCt))
                    {
                        if (!string.IsNullOrEmpty(token))
                        {
                            await ttsTextChannel.Writer.WriteAsync(token, turnCt);
                            var sseData = _engineLatch.Serialize(new { content = token });
                            await Response.WriteAsync($"event: message\ndata: {sseData}\n\n", turnCt);
                            await Response.Body.FlushAsync(turnCt);
                        }
                    }
                    ttsTextChannel.Writer.TryComplete();
                }
                catch (Exception ex)
                {
                    ttsTextChannel.Writer.TryComplete(ex);
                    throw;
                }

                await audioPumpTask;
                //Writes as SSE Event.
                await Response.WriteAsync($"event: tts\ndata: {_engineLatch.Serialize(new { turnId, status = "completed" })}\n\n", turnCt);
                await Response.WriteAsync("event: complete\ndata: {}\n\n", turnCt);
                await Response.Body.FlushAsync(turnCt); //push the data to the client.
                await _outputCacheStore.EvictByTagAsync(PoliciesTags.UserDataTag, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                ttsSession.Cancel();
                ttsTextChannel.Writer.TryComplete();
                if (audioPumpTask is not null)
                {
                    try { await audioPumpTask; }
                    catch (OperationCanceledException) { }
                    catch (Exception pumpEx)
                    {
                        _logger.LogWarning(pumpEx, "TTS pump ended with error while canceling turn {TurnId}.", turnId);
                    }
                }
            }
            catch (Exception ex)
            {
                ttsSession.Cancel();
                ttsTextChannel.Writer.TryComplete(ex);
                if (audioPumpTask is not null)
                {
                    try { await audioPumpTask; } catch { }
                }
                _logger.LogError(ex, "Voice turn failed for session {SessionId}, turn {TurnId}", request.SessionId, turnId);

                if (!HttpContext.RequestAborted.IsCancellationRequested)
                {
                    var errJson = _engineLatch.Serialize(new { errorMessage = ex.Message });
                    await Response.WriteAsync($"event: error\ndata: {errJson}\n\n", CancellationToken.None);
                    await Response.Body.FlushAsync(CancellationToken.None);
                }
            }
        }

        [HttpPost("interrupt")]
        public IActionResult Interrupt([FromBody] VoiceInterruptRequest request)
        {
            if (!_sessionRegistry.TryGet(request.SessionId, out var context) || context is null)
                return Ok(new { interrupted = false });

            var currentUserId = _userService?.GetCurrentUser?.UserId;
            if (!string.IsNullOrEmpty(context.UserId) &&
                !string.Equals(context.UserId, currentUserId, StringComparison.Ordinal))
            {
                return Forbid();
            }

            context.InterruptActiveTurn();
            return Ok(new { interrupted = true });
        }
    }
}