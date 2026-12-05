using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.Entities;
using AIEngineConnectivity.Helpers;
using AIEngineConnectivity.Models;
using AIEngineConnectivity.Repositories;
using AIEngineConnectivity.Services;
using Microsoft.AspNetCore.JsonPatch;
using Microsoft.AspNetCore.Mvc;
using System.Runtime.CompilerServices;
using System.Text;
using static AIEngineConnectivity.Models.EngineProjectDtos;

namespace AIEngineGateway.Services
{
#nullable disable
    public class ConversationService : IConversationService
    {
        private readonly IUserService _UserService;
        private readonly IRepositoryWrapper _Repository;
        private readonly IAIOrchestrator _aIOrchestrator;
        private readonly IEngineScheduler _engineScheduler;
        private readonly ICacheService _cacheService;
        public ConversationService(IUserService userService, IRepositoryWrapper repository,
            IAIOrchestrator aIOrchestrator, IEngineScheduler engineScheduler, ICacheService cacheService)
        {
            _UserService = userService;
            _Repository = repository;
            _aIOrchestrator = aIOrchestrator;
            _engineScheduler = engineScheduler;
            _cacheService = cacheService;
        }

        public async Task<object> DeleteConversation(Guid conversationId, CancellationToken cancellationToken)
        {
            await _Repository.ExecuteInTransactionAsync(async () =>
            {
                var currentUser = _UserService.GetCurrentUser;
                var conversation = await _Repository.ConversationRepository
                        .GetConversation(conversationId, currentUser.UserId, cancellationToken);
                if (conversation is null)
                    throw new Exception($"Conversation with Id {conversationId} Not Found");

                await _Repository.ConversationRepository.DeleteConversation(conversation);
                var now = DateTime.UtcNow;

                var entity = new RecycleBin
                {
                    Id = Guid.NewGuid(),
                    EntityId = conversationId.ToString(),
                    DeletedBy = _UserService.GetCurrentUser?.UserId,
                    ItemId = RecycleItem.conversation,
                    CreatedAt = now,
                    ModifiedAt = now
                };

                await _Repository.GetEngineRepo<RecycleBin>().AddAsync(entity, cancellationToken);
                await _Repository.SaveChangesAsync(cancellationToken);
                await _engineScheduler.DeleteEngineRecycleItems(entity, cancellationToken);
            }, cancellationToken);

            var currentUser = _UserService.GetCurrentUser;
            await _cacheService.RemoveAsync(CacheKeys.Conversation(conversationId), cancellationToken);
            await _cacheService.RemoveAsync(CacheKeys.UserConversations(currentUser.UserId), cancellationToken);

            return new
            {
                response = "Ok"
            };
        }

        public async Task<object> GetConversationById(Guid conversationId, CancellationToken cancellationToken)
        {
            var currentUser = _UserService.GetCurrentUser;
            var cacheKey = CacheKeys.Conversation(conversationId);
            return await _cacheService.GetOrCreateAsync(cacheKey, async ct =>
            {
                return await _Repository.ConversationRepository
                .GetConversationWithMessages(conversationId, currentUser.UserId, cancellationToken);
            }, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(2), new[] { CacheKeys.TagUser(currentUser.UserId) }, cancellationToken);
        }

        public async Task<object> GetConversations(CancellationToken cancellationToken)
        {
            var currentUser = _UserService.GetCurrentUser;
            var cacheKey = CacheKeys.UserConversations(currentUser.UserId);
            return await _cacheService.GetOrCreateAsync(cacheKey, async ct =>
            {
                return await _Repository.ConversationRepository
                                    .GetUserConversations(currentUser.UserId, cancellationToken);
            }, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), new[] { CacheKeys.TagUser(currentUser.UserId) }, cancellationToken);
        }

        public async Task<object> GetFavouriteConversations(CancellationToken cancellationToken)
        {
            var currentUser = _UserService.GetCurrentUser;
            var conversations = await _Repository.ConversationRepository.GetUserFavoriteConversations(currentUser.UserId, cancellationToken);
            return conversations;
        }

        public async Task<ChatStreamResult> SendMessage(Guid? conversationId, Guid? projectID, MessagePayload messagePayload, CancellationToken cancellationToken)
        {
            var currentUser = _UserService.GetCurrentUser;
            Conversation conversation = null;

            if (conversationId is null)
            {
                conversation = new Conversation
                {
                    ConversationId = Guid.NewGuid(),
                    UserId = int.Parse(currentUser.UserId),
                    Title = messagePayload.Content.Length > 50 ? messagePayload.Content[..30] + "..." : messagePayload.Content,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    ModelUsed = messagePayload.Model,
                    ProjectId = projectID ?? null
                };

                await _Repository.GetEngineRepo<Conversation>().AddAsync(conversation, cancellationToken);
                await _Repository.SaveChangesAsync(cancellationToken);
            }
            else
            {
                if (projectID is not null)
                {
                    conversation = await _Repository.GetEngineRepo<Conversation>()
                        .FirstOrDefaultAsync(c => c.ConversationId == conversationId &&
                                             c.ProjectId == projectID &&
                                             c.UserId == int.Parse(currentUser.UserId), cancellationToken);
                }
                else
                {
                    conversation = await _Repository.ConversationRepository
                        .GetConversation(conversationId.Value, currentUser.UserId, cancellationToken);
                }

                if (conversation is null)
                    throw new Exception("Conversation is empty");
            }

            var userMessage = new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Content = messagePayload.Content,
                MessageSentAt = DateTime.UtcNow
            };

            await _Repository.GetEngineRepo<Message>().AddAsync(userMessage, cancellationToken);
            var history = await _Repository.ConversationRepository.LoadHistory(conversation.Id, cancellationToken);
            var aiRequest = new AIRequest
            {
                Prompt = messagePayload.Content,
                ConversationHistory = history,
                Model = messagePayload.Model,
                Provider = messagePayload.Provider
            };

            try
            {
                return new ChatStreamResult
                {
                    ConversationId = conversation.ConversationId,
                    Title = conversation.Title,
                    IsNewConversation = conversationId is null,
                    Stream = StreamEngineResponseAsync(conversation, aiRequest, _UserService.GetCurrentUser.UserId, cancellationToken)
                };
            }
            catch
            {
                throw;
            }
        }

        private async IAsyncEnumerable<string> StreamEngineResponseAsync(Conversation conversation, AIRequest aIRequest,
            string userId, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var responseBuilder = new StringBuilder();
            await foreach (var chunk in _aIOrchestrator.ChatAsync(aIRequest, cancellationToken))
            {
                responseBuilder.Append(chunk);
                yield return chunk;
            }

            var completeResponse = responseBuilder.ToString();
            var assistantMessage = new Message
            {
                ConversationId = conversation.Id,
                RoleId = 2,
                Content = completeResponse,
                MessageSentAt = DateTime.UtcNow
            };

            await _Repository.ExecuteInTransactionAsync(async () =>
            {
                await _Repository.GetEngineRepo<Message>().AddAsync(assistantMessage, cancellationToken);
                conversation.UpdatedAt = DateTime.UtcNow;
                conversation.LastMessageAt = DateTime.UtcNow;
            }, cancellationToken);

            await _cacheService.RemoveAsync(CacheKeys.Conversation(conversation.ConversationId), cancellationToken);
            await _cacheService.RemoveAsync(CacheKeys.UserConversations(userId), cancellationToken);
        }

        public async Task<object> UpdateConversation(Guid conversationId, [FromBody] JsonPatchDocument<ConversationPathDTO> jsonPatchDocument, CancellationToken cancellation)
        {
            var currentUser = _UserService.GetCurrentUser;
            var conversation = await _Repository.ConversationRepository
                .GetConversation(conversationId, currentUser.UserId, cancellation);
            if (conversation is null) throw new Exception("Conservations Not Found");

            ConversationPathDTO conversationPathDTO = new ConversationPathDTO
            {
                Title = conversation.Title,
                IsArchived = conversation.IsArchived,
                IsPinned = conversation.IsPinned,
                IsFavorite = conversation.IsFavorite,
                ModelUsed = conversation.ModelUsed
            };

            jsonPatchDocument.ApplyTo(conversationPathDTO);

            var operation = jsonPatchDocument.Operations.First();

            switch (operation.path)
            {
                case ConversationUpdatingPaths.Title:
                    conversation.Title = conversationPathDTO.Title;
                    break;
                case ConversationUpdatingPaths.IsPinned:
                    if (conversation.IsArchived && (conversationPathDTO.IsPinned ?? false))
                        throw new Exception("Archived Conversation Can't be Pinned");
                    conversation.IsPinned = conversationPathDTO.IsPinned ?? conversation.IsPinned;
                    break;
                case ConversationUpdatingPaths.IsArchived:
                    conversation.IsPinned = false;
                    conversation.IsFavorite = false;
                    conversation.IsArchived = conversationPathDTO.IsArchived ?? conversation.IsArchived;
                    break;
                case ConversationUpdatingPaths.IsFavorite:
                    if (conversation.IsArchived)
                        throw new Exception("Archived Conversation Can't be Favorite");
                    conversation.IsPinned = false;
                    conversation.IsFavorite = conversationPathDTO.IsFavorite ?? conversation.IsFavorite;
                    break;
                case ConversationUpdatingPaths.ModelUsed:
                    conversation.ModelUsed = conversationPathDTO.ModelUsed ?? conversation.ModelUsed;
                    break;
                default:
                    break;
            }
            await _Repository.SaveChangesAsync(cancellation);
            await _cacheService.RemoveAsync(CacheKeys.Conversation(conversationId), cancellation);
            await _cacheService.RemoveAsync(CacheKeys.UserConversations(currentUser.UserId), cancellation);
            return new
            {
                response = "Update Conversation Successfully"
            };
        }

        public async Task<object> GetArchiveChatsAsync(ArchiveChatRequest archiveChatRequest, CancellationToken cancellationToken)
        {
            var userId = _UserService.GetCurrentUser;
            var result = await _Repository.ConversationRepository.GetUserArchiveConversation(userId.UserId, archiveChatRequest, cancellationToken);
            return result;
        }

        public async Task<Guid> CreateProjectAsync(CreateEmptyProject createEmptyProject, CancellationToken cancellation)
        {
            var userId = _UserService.GetCurrentUser.UserId;
            if (!int.TryParse(userId, out int createdUserId))
            {
                throw new Exception("Unable to Get the UserId");
            }
            var dateTime = DateTime.UtcNow;
            var entity = new Project
            {
                Name = createEmptyProject.Name,
                Description = createEmptyProject.Description,
                CreatedByUserId = createdUserId,
                CreatedAt = dateTime,
                UpdatedAt = dateTime,
            };
            await _Repository.GetEngineRepo<Project>().AddAsync(entity, cancellation);
            await _Repository.SaveChangesAsync();
            return entity.Id;
        }

        public async Task<List<CurrentUserProject>> GetCurrentUserProjectAsync(CancellationToken cancellationToken)
        {
            try
            {
                var userId = _UserService.GetCurrentUser.UserId;
                if (!int.TryParse(userId, out int createdUserId))
                {
                    throw new Exception("Unable to Get the UserId");
                }
                return await _Repository.ConversationRepository.GetCurrentUserProjectAsync(createdUserId, false, cancellationToken);
            }
            catch
            {
                throw;
            }
        }

        public async Task<List<ProjectConversations>> GetProjectConversationsAsync(Guid ProjectId, CancellationToken cancellationToken)
        {
            try
            {
                var userId = _UserService.GetCurrentUser.UserId;
                if (!int.TryParse(userId, out int createdUserId))
                {
                    throw new Exception("Unable to Get the UserId");
                }
                return await _Repository.ConversationRepository.GetProjectConversations(createdUserId, ProjectId, cancellationToken);
            }
            catch
            {
                throw;
            }

        }
    }
}
