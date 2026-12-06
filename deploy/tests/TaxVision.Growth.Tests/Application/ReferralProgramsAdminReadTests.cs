using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Growth.Api.Controllers;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Admin;
using TaxVision.Referrals.Application.Programs.Common;
using TaxVision.Referrals.Domain.Codes;
using TaxVision.Referrals.Domain.Fraud;
using TaxVision.Referrals.Domain.Programs;
using TaxVision.Referrals.Domain.Rewards;
using HasPermissionAttribute = BuildingBlocks.Web.ActorTypeAuthorization.HasPermissionAttribute;

namespace TaxVision.Growth.Tests.Application;

/// <summary>
/// La consola lista los programas de referidos (también los Draft) y abre uno por id: mismo DTO que devuelven las
/// escrituras de programa, paginado del más nuevo al más viejo y con el permiso de lectura de programas.
/// </summary>
public sealed class ReferralProgramsAdminReadTests
{
    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task Invalid_paging_is_rejected_without_querying(int page, int size)
    {
        var readModel = new ProgramsReadModel();

        var result = await ReferralAdminQueryHandler.Handle(
            new ListReferralProgramsAdminQuery(null, page, size),
            readModel,
            default
        );

        Assert.Equal("Referrals.InvalidPaging", result.Error.Code);
        Assert.Null(readModel.LastStatus);
    }

    [Fact]
    public async Task An_unknown_status_is_rejected_and_a_known_one_filters()
    {
        var readModel = new ProgramsReadModel();

        var bad = await ReferralAdminQueryHandler.Handle(
            new ListReferralProgramsAdminQuery("Bogus"),
            readModel,
            default
        );
        var draft = await ReferralAdminQueryHandler.Handle(
            new ListReferralProgramsAdminQuery("draft", 2, 5),
            readModel,
            default
        );

        Assert.Equal("Referrals.InvalidStatus", bad.Error.Code);
        Assert.True(draft.IsSuccess);
        Assert.Equal(ReferralProgramStatus.Draft, readModel.LastStatus);
        Assert.Equal(2, draft.Value.Page);
        Assert.Equal(5, draft.Value.Size);
    }

    [Fact]
    public async Task A_program_by_id_returns_the_same_dto_as_the_writes()
    {
        var program = Program(ReferralProgramStatus.Draft);
        var readModel = new ProgramsReadModel(program);

        var found = await ReferralAdminQueryHandler.Handle(
            new GetReferralProgramAdminQuery(program.ProgramId),
            readModel,
            default
        );
        var missing = await ReferralAdminQueryHandler.Handle(
            new GetReferralProgramAdminQuery(Guid.NewGuid()),
            readModel,
            default
        );

        Assert.Same(program, found.Value);
        Assert.Equal("ReferralProgram.NotFound", missing.Error.Code);
    }

    [Theory]
    [InlineData(nameof(ReferralProgramsAdminController.List), "")]
    [InlineData(nameof(ReferralProgramsAdminController.GetById), "{programId:guid}")]
    public void The_reads_require_the_platform_program_permission(string action, string template)
    {
        var method = typeof(ReferralProgramsAdminController).GetMethod(action)!;

        Assert.Equal(template, method.GetCustomAttribute<HttpGetAttribute>()!.Template ?? string.Empty);
        Assert.Equal(
            HasPermissionAttribute.PolicyPrefix + GrowthPermissions.ReferralsProgramManage,
            method.GetCustomAttribute<HasPermissionAttribute>()!.Policy
        );
    }

    private static TenantReferralProgramResult Program(ReferralProgramStatus status) =>
        new(
            Guid.NewGuid(),
            "T2T-NEXT",
            "Next program",
            ReferralProgramScope.Platform,
            ReferralFlowType.TenantToTenant,
            status,
            1,
            new TenantReferralProgramPolicyResult(
                30,
                default,
                default,
                0,
                null,
                30,
                12,
                ReferralRewardType.WalletCredit,
                "wallet-credit",
                1000
            ),
            DateTime.UtcNow,
            null
        );

    private sealed class ProgramsReadModel(params TenantReferralProgramResult[] programs) : IReferralAdminReadModel
    {
        public ReferralProgramStatus? LastStatus { get; private set; }

        public Task<PagedResult<TenantReferralProgramResult>> ListProgramsAsync(
            ReferralProgramStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        )
        {
            LastStatus = status;
            return Task.FromResult(new PagedResult<TenantReferralProgramResult>(programs, page, size, programs.Length));
        }

        public Task<TenantReferralProgramResult?> GetProgramAsync(Guid programId, CancellationToken ct = default) =>
            Task.FromResult(programs.FirstOrDefault(p => p.ProgramId == programId));

        public Task<PagedResult<ReferralCodeAdminRow>> ListCodesAsync(
            Guid? ownerTenantId,
            ReferralCodeStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<PagedResult<ReferralRewardAdminRow>> ListRewardsAsync(
            ReferralRewardCaseStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<PagedResult<ReferralFraudReviewAdminRow>> ListFraudReviewsAsync(
            FraudReviewStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }
}
