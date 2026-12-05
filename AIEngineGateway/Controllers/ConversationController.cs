using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.Helpers;
using AIEngineConnectivity.Models;
using AIEngineConnectivity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.JsonPatch;
using Microsoft.AspNetCore.OutputCaching;
using static AIEngineConnectivity.Models.EngineProjectDtos;

namespace AIEngineGateway.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ConversationController : ControllerBase
    {
        private readonly IConversationService _conversationService;
        private readonly ILogger<ConversationController> _logger;
        private readonly IOutputCacheStore _outputCacheStore;
        private readonly IEngineLatch _engineLatch;
        public ConversationController(IConversationService conversationService,
            ILogger<ConversationController> logger, IOutputCacheStore outputCacheStore, IEngineLatch engineLatch)
        {
            _conversationService = conversationService;
            _logger = logger;
            _outputCacheStore = outputCacheStore;
            _engineLatch = engineLatch;
        }

        [HttpGet]
        [Route("GetConversations")]
        [OutputCache(PolicyName = CachePolicies.UserCachePolicy)]
        public async Task<IActionResult> GetConversations(CancellationToken cancellationToken) //used for get all the conversations to display side nav bar in prompt space.
        {
            try
            {
                var conversations = await _conversationService.GetConversations(cancellationToken);
                return Ok(conversations);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                throw;
            }
        }

        [HttpGet]
        [Route("GetFavouriteConversations")]
        [OutputCache(PolicyName = CachePolicies.UserCachePolicy)]
        public async Task<IActionResult> GetFavouriteConversations(CancellationToken cancellationToken) //used for get all the favourite conversations to display side nav bar in prompt space.
        {
            try
            {
                var conversations = await _conversationService.GetFavouriteConversations(cancellationToken);
                return Ok(conversations);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                throw;
            }
        }

        [HttpGet]
        [Route("GetConversation/{conversationId}")]
        [OutputCache(PolicyName = CachePolicies.UserCachePolicy)]
        public async Task<IActionResult> GetConversationById(Guid conversationId, CancellationToken cancellationToken) // used to get the single conversations.
        {
            try
            {
                var conversation = await _conversationService.GetConversationById(conversationId, cancellationToken);
                return Ok(conversation);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                throw new Exception(ex.Message);
            }
        }

        [HttpPost]
        [Route("send/{conversationId}/message")]
        public async Task SendMessage(Guid conversationId, [FromBody] AIRequest aiRequest,
            CancellationToken cancellationToken)
        {
            try
            {
                MessagePayload messagePayload = new MessagePayload()
                {
                    Content = aiRequest.Prompt,
                    Model = aiRequest.Model,
                    Provider = aiRequest.Provider
                };
                await StreamEngineResponseAsync(conversationId, aiRequest.ProjectId, messagePayload, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                throw new Exception(ex.Message);
            }
        }

        [HttpPost]
        [Route("send/message")]
        public async Task SendNewMessage([FromBody] AIRequest aiRequest, CancellationToken cancellationToken)
        {
            try
            {
                MessagePayload messagePayload = new MessagePayload()
                {
                    Content = aiRequest.Prompt,
                    Model = aiRequest.Model,
                    Provider = aiRequest.Provider
                };

                await StreamEngineResponseAsync(null, aiRequest.ProjectId, messagePayload, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                throw new Exception(ex.Message);
            }
        }

        private async Task StreamEngineResponseAsync(Guid? conversationId, Guid? ProjectId, MessagePayload messagePayload, CancellationToken cancellationToken)
        {
            Response.ContentType = "text/event-stream";
            Response.Headers.CacheControl = "no-cache";
            Response.Headers.Append("X-Accel-Buffering", "no");

            var result = await _conversationService.SendMessage(conversationId, ProjectId, messagePayload, cancellationToken);
            var metadata = _engineLatch.Serialize(new
            {
                conversationId = result.ConversationId,
                title = result.Title,
                isNewConversation = result.IsNewConversation
            });

            await Response.WriteAsync($"event: metadata\ndata: {metadata}\n\n", cancellationToken);
            await foreach (var chunk in result.Stream.WithCancellation(cancellationToken))
            {
                var data = _engineLatch.Serialize(new
                {
                    content = chunk
                });
                await Response.WriteAsync($"event: message\ndata: {data}\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
            await Response.WriteAsync("event: complete\ndata: {}\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
            await _outputCacheStore.EvictByTagAsync(PoliciesTags.UserDataTag, cancellationToken);
        }

        [HttpDelete]
        [Route("Delete/{conversationId}")]
        public async Task<IActionResult> DeleteConversation(Guid conversationId, CancellationToken cancellationToken)
        {
            var response = await _conversationService.DeleteConversation(conversationId, cancellationToken);
            await _outputCacheStore.EvictByTagAsync(PoliciesTags.UserDataTag, cancellationToken);
            return Ok(response);
        }

        [HttpPatch]
        [Route("Update/{conversationId}")]
        public async Task<IActionResult> UpdateConversation(Guid conversationId, [FromBody]
        JsonPatchDocument<ConversationPathDTO> jsonPatchDocument, CancellationToken cancellationToken)
        {
            try
            {
                if (jsonPatchDocument is null)
                    return BadRequest("Updating Entity should not be null");

                var operation = jsonPatchDocument.Operations.First();
                if (!string.Equals(operation.op, "replace", StringComparison.OrdinalIgnoreCase))
                    return BadRequest("Only Updating is Allowed");

                HashSet<string> allowedPaths = new HashSet<string>
            {
                ConversationUpdatingPaths.Title,
                ConversationUpdatingPaths.IsArchived,
                ConversationUpdatingPaths.IsFavorite,
                ConversationUpdatingPaths.IsPinned,
                ConversationUpdatingPaths.ModelUsed
            };
                if (!allowedPaths.Contains(operation.path))
                    return BadRequest($"Operation {operation.path} is not allowed");

                if (operation.path.Equals(ConversationUpdatingPaths.Title, StringComparison.OrdinalIgnoreCase)
                    && (operation.value is not string givenTitle || string.IsNullOrWhiteSpace(givenTitle)))
                    return BadRequest("Invalid Title For The Conversation");

                if (operation.path.Equals(ConversationUpdatingPaths.ModelUsed, StringComparison.OrdinalIgnoreCase)
                    && (operation.value is not string modelUsed || string.IsNullOrWhiteSpace(modelUsed)))
                    return BadRequest("Invalid Model For The Conversation");

                var response = await _conversationService.UpdateConversation(conversationId, jsonPatchDocument,
                                        cancellationToken);
                await _outputCacheStore.EvictByTagAsync(PoliciesTags.UserDataTag, cancellationToken);
                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                throw new Exception(ex.Message);
            }
        }

        [HttpPost("speech/transcribe")]
        public async Task<IActionResult> UploadAudio(IFormFile audioFile, CancellationToken cancellation)
        {
            throw new NotImplementedException();
        }

        [HttpGet("GetArchiveChats")]
        [OutputCache(PolicyName = CachePolicies.UserCachePolicy)]
        public async Task<IActionResult> GetArchiveChats([FromQuery] ArchiveChatRequest archieveChatRequest, CancellationToken cancellationToken)
        {
            try
            {
                //default values.
                if (archieveChatRequest.Page <= 0)
                    archieveChatRequest.Page = 1;

                if (archieveChatRequest.PageSize <= 0)
                    archieveChatRequest.PageSize = 10;

                var response = await _conversationService.GetArchiveChatsAsync(archieveChatRequest, cancellationToken);

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                return StatusCode(StatusCodes.Status500InternalServerError, "Something went wrong");
            }
        }

        [HttpPost("uploadFile")]
        [RequestSizeLimit(209_715_200)]
        public async Task<IActionResult> UploadFile([FromQuery] Guid ConversationId, [FromForm] IFormFile file,
            CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        [HttpPost("createProject")]
        public async Task<IActionResult> CreateProject(CreateEmptyProject createEmptyProject, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _conversationService.CreateProjectAsync(createEmptyProject, cancellationToken);
                await _outputCacheStore.EvictByTagAsync(PoliciesTags.UserDataTag, cancellationToken);
                return Ok(result);
            }
            catch
            {
                throw;
            }
        }

        [HttpGet("getUserProjects")]
        [OutputCache(PolicyName = CachePolicies.UserCachePolicy)]
        public async Task<IActionResult> GetUserCurrentUserProject(CancellationToken cancellationToken)
        {
            try
            {
                var projects = await _conversationService.GetCurrentUserProjectAsync(cancellationToken);
                return Ok(projects);
            }
            catch
            {
                throw;
            }
        }

        [HttpGet("getConversationProject/{ProjectId:guid}")]
        [OutputCache(PolicyName = CachePolicies.UserCachePolicy)]
        public async Task<IActionResult> GetProjectConversationsAsync(Guid ProjectId, CancellationToken cancellationToken)
        {
            try
            {
                var project = await _conversationService.GetProjectConversationsAsync(ProjectId, cancellationToken);
                return Ok(project);
            }
            catch
            {
                throw;
            }
        }
    }
}
