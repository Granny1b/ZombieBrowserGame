using Game.Contracts.GameServer;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Data;

/// <summary>
/// The API's only database context. Table and column names are snake_case
/// (EFCore.NamingConventions, configured in <see cref="DatabaseServiceCollectionExtensions"/>).
/// Schema changes go through EF Core migrations in backend/Api/Migrations, never by hand.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<ContentVersion> ContentVersions => Set<ContentVersion>();

    public DbSet<ItemDefinition> ItemDefinitions => Set<ItemDefinition>();

    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<LoginSession> LoginSessions => Set<LoginSession>();

    public DbSet<Character> Characters => Set<Character>();

    public DbSet<GameServer> GameServers => Set<GameServer>();

    public DbSet<GameServerRun> GameServerRuns => Set<GameServerRun>();

    public DbSet<WorldSession> WorldSessions => Set<WorldSession>();

    public DbSet<JoinTicket> JoinTickets => Set<JoinTicket>();

    public DbSet<ItemInstance> ItemInstances => Set<ItemInstance>();

    public DbSet<ItemAuditEntry> ItemAudit => Set<ItemAuditEntry>();

    public DbSet<JournalRefusal> JournalRefusals => Set<JournalRefusal>();

    public DbSet<CharacterMission> CharacterMissions => Set<CharacterMission>();

    public DbSet<BugReport> BugReports => Set<BugReport>();

    public DbSet<AccountRelation> AccountRelations => Set<AccountRelation>();

    public DbSet<Party> Parties => Set<Party>();

    public DbSet<PartyMember> PartyMembers => Set<PartyMember>();

    public DbSet<PartyInvite> PartyInvites => Set<PartyInvite>();

    public DbSet<ModerationLogEntry> ModerationLog => Set<ModerationLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContentVersion>(entity =>
        {
            entity.ToTable("content_versions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.PublishedAt).IsRequired();
            entity.Property(e => e.PublishedBy).IsRequired().HasMaxLength(ContentVersion.PublishedByMaxLength);
            entity.Property(e => e.Notes);
            entity.Property(e => e.ContentHash).IsRequired().HasMaxLength(ContentVersion.ContentHashMaxLength);
            entity.HasOne<ContentVersion>()
                .WithMany()
                .HasForeignKey(e => e.BaseVersionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(e => e.Definitions)
                .WithOne()
                .HasForeignKey(e => e.ContentVersionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ItemDefinition>(entity =>
        {
            entity.ToTable("item_definitions");
            entity.HasKey(e => new { e.ContentVersionId, e.DefinitionId });
            entity.Property(e => e.DefinitionId).HasMaxLength(ItemDefinition.DefinitionIdMaxLength);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(ItemDefinition.TypeMaxLength);
            entity.Property(e => e.Data).IsRequired().HasColumnType("jsonb");
        });

        CreateAccounts(modelBuilder);
        CreateGameServers(modelBuilder);
        CreateItems(modelBuilder);
        CreateSocial(modelBuilder);
    }

    private static void CreateAccounts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(entity =>
        {
            entity.ToTable("accounts", table => table.HasCheckConstraint("ck_accounts_role", "role IN ('player', 'admin')"));
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(Account.NameMaxLength);
            entity.Property(e => e.NameKey).HasMaxLength(Account.NameMaxLength);
            entity.Property(e => e.PasswordHash).HasMaxLength(Account.PasswordHashMaxLength);

            // A default in the database too: the API version before this column does not know it and must still be able to
            // make accounts after a rollback.
            entity.Property(e => e.Role).HasMaxLength(AccountRoles.MaxLength).HasDefaultValue(AccountRoles.Player);
            entity.HasIndex(e => e.NameKey).IsUnique();
            entity.HasOne<Character>().WithMany().HasForeignKey(e => e.SelectedCharacterId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<LoginSession>(entity =>
        {
            entity.ToTable("login_sessions");
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Character>(entity =>
        {
            entity.ToTable("characters", table => table.HasCheckConstraint("ck_characters_needs",
                $"food BETWEEN 0 AND {GameServerRules.FullNeeds} AND water BETWEEN 0 AND {GameServerRules.FullNeeds}"));
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(Account.NameMaxLength);
            entity.Property(e => e.NameKey).HasMaxLength(Account.NameMaxLength);
            entity.Property(e => e.MapId).HasMaxLength(Character.MapIdMaxLength);

            // Defaults in the database too (ADR 023 S8): old rows are full and not bleeding, and the API version before these
            // columns can still make characters after a rollback. The sentinel is a value never stored, so EF always writes
            // the value it has, also an empty 0.
            entity.Property(e => e.Food).HasDefaultValue(GameServerRules.FullNeeds).HasSentinel(-1);
            entity.Property(e => e.Water).HasDefaultValue(GameServerRules.FullNeeds).HasSentinel(-1);
            entity.Property(e => e.Bleeding).HasDefaultValue(false);
            entity.HasIndex(e => e.NameKey).IsUnique();
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);

            // Lets world_sessions and join_tickets point at (character, account), so that neither can ever hold somebody
            // else's character.
            entity.HasAlternateKey(e => new { e.Id, e.AccountId });
        });
    }

    private static void CreateGameServers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<GameServer>(entity =>
        {
            entity.ToTable("game_servers");
            entity.Property(e => e.Id).HasMaxLength(GameServer.IdMaxLength);
        });

        modelBuilder.Entity<GameServerRun>(entity =>
        {
            entity.ToTable("game_server_runs");
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.MapId).HasMaxLength(Character.MapIdMaxLength);
            entity.Property(e => e.Build).HasMaxLength(GameServerRun.BuildMaxLength);
            entity.Property(e => e.ContentVersion).HasDefaultValue(0L);
            entity.Property(e => e.EndReason).HasMaxLength(EndReasons.MaxLength);
            entity.HasOne<GameServer>().WithMany().HasForeignKey(e => e.ServerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.ServerId, "ix_game_server_runs_current").HasDatabaseName("ix_game_server_runs_current").IsUnique().HasFilter("ended_at IS NULL");
        });

        modelBuilder.Entity<WorldSession>(entity =>
        {
            entity.ToTable("world_sessions");
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.EndReason).HasMaxLength(EndReasons.MaxLength);
            entity.HasOne<Character>().WithMany().HasForeignKey(e => new { e.CharacterId, e.AccountId })
                .HasPrincipalKey(e => new { e.Id, e.AccountId }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<GameServerRun>().WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.AccountId, "ix_world_sessions_open_account").HasDatabaseName("ix_world_sessions_open_account").IsUnique().HasFilter("ended_at IS NULL");
            entity.HasIndex(e => new { e.AccountId, e.StartedAt });
        });

        modelBuilder.Entity<CharacterMission>(entity =>
        {
            entity.ToTable("character_missions", table => table.HasCheckConstraint("ck_character_missions_step", "step >= 0"));
            entity.HasKey(e => new { e.CharacterId, e.MissionId });
            entity.Property(e => e.MissionId).HasMaxLength(CharacterMission.MissionIdMaxLength);
            entity.HasOne<Character>().WithMany().HasForeignKey(e => e.CharacterId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BugReport>(entity =>
        {
            entity.ToTable("bug_reports");
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Text).HasMaxLength(Contracts.Reports.ReportRules.MaxTextLength);
            entity.Property(e => e.Log).HasMaxLength(Contracts.Reports.ReportRules.MaxLogLength);
            entity.Property(e => e.MapId).HasMaxLength(Character.MapIdMaxLength);
            entity.Property(e => e.Build).HasMaxLength(GameServerRun.BuildMaxLength);
            entity.Property(e => e.ContentHash).HasMaxLength(BugReport.ContentHashMaxLength);
            entity.Property(e => e.Device).HasMaxLength(BugReport.DeviceMaxLength);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.AccountId, e.At });
            entity.HasIndex(e => new { e.At, e.Id });
        });

        modelBuilder.Entity<JoinTicket>(entity =>
        {
            entity.ToTable("join_tickets");
            entity.HasKey(e => e.Hash);
            entity.Property(e => e.ServerId).HasMaxLength(GameServer.IdMaxLength);
            entity.HasIndex(e => e.AccountId);
            entity.HasOne<Character>().WithMany().HasForeignKey(e => new { e.CharacterId, e.AccountId })
                .HasPrincipalKey(e => new { e.Id, e.AccountId }).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<JournalRefusal>(entity =>
        {
            entity.ToTable("journal_refusals");
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.Payload).HasColumnType("json"); // not jsonb: that refuses some valid JSON (a zero character)
            entity.HasOne<GameServerRun>().WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.RunId, e.FirstSeq }).IsUnique();
        });
    }

    private static void CreateItems(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ItemInstance>(entity =>
        {
            entity.ToTable("item_instances", table =>
            {
                table.HasCheckConstraint("ck_item_instances_one_owner",
                    "num_nonnulls(character_id, stash_account_id, world_run_id) = 1");
                table.HasCheckConstraint("ck_item_instances_place",
                    "(character_id IS NOT NULL) = (container IS NOT NULL) AND (world_run_id IS NULL) = (slot IS NOT NULL)");
                table.HasCheckConstraint("ck_item_instances_container",
                    "container IS NULL OR container = 'backpack' OR (container = 'equipment' AND slot <= 6)");
                table.HasCheckConstraint("ck_item_instances_amounts",
                    "quantity >= 1 AND durability >= 0 AND loaded_rounds >= 0 AND (slot IS NULL OR slot >= 0) " +
                    "AND (loaded_rounds > 0) = (loaded_ammo_id IS NOT NULL)");
            });
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.DefinitionId).HasMaxLength(ItemInstance.DefinitionIdMaxLength);
            entity.Property(e => e.LoadedAmmoId).HasMaxLength(ItemInstance.DefinitionIdMaxLength);
            entity.Property(e => e.Container).HasMaxLength(ItemInstance.ContainerMaxLength);
            entity.Property(e => e.Attachments).HasMaxLength(ItemInstance.AttachmentsMaxLength);
            entity.HasOne<Character>().WithMany().HasForeignKey(e => e.CharacterId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.StashAccountId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<GameServerRun>().WithMany().HasForeignKey(e => e.WorldRunId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ItemAuditEntry>(entity =>
        {
            entity.ToTable("item_audit");
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.DefinitionId).HasMaxLength(ItemInstance.DefinitionIdMaxLength);
            entity.Property(e => e.LoadedAmmoBefore).HasMaxLength(ItemInstance.DefinitionIdMaxLength);
            entity.Property(e => e.LoadedAmmoAfter).HasMaxLength(ItemInstance.DefinitionIdMaxLength);
            entity.Property(e => e.AttachmentsBefore).HasMaxLength(ItemInstance.AttachmentsMaxLength);
            entity.Property(e => e.AttachmentsAfter).HasMaxLength(ItemInstance.AttachmentsMaxLength);
            entity.Property(e => e.Reason).HasMaxLength(ItemAuditEntry.ReasonMaxLength);
            entity.Property(e => e.FromOwner).HasMaxLength(ItemAuditEntry.OwnerMaxLength);
            entity.Property(e => e.ToOwner).HasMaxLength(ItemAuditEntry.OwnerMaxLength);
            entity.HasIndex(e => new { e.ItemId, e.Id });
            entity.HasIndex(e => new { e.RunId, e.Id });
            entity.HasIndex(e => e.ItemId, "ix_item_audit_first").HasDatabaseName("ix_item_audit_first").IsUnique().HasFilter("first");
        });
    }

    private static void CreateSocial(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AccountRelation>(entity =>
        {
            entity.ToTable("account_relations", table =>
            {
                table.HasCheckConstraint("ck_account_relations_kind", "kind IN ('requested', 'friend', 'blocked')");
                table.HasCheckConstraint("ck_account_relations_other", "account_id <> other_account_id");
            });
            entity.HasKey(e => new { e.AccountId, e.OtherAccountId });
            entity.Property(e => e.Kind).HasMaxLength(RelationKinds.MaxLength);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.OtherAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Party>(entity =>
        {
            entity.ToTable("parties");
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.StartNo).HasDefaultValue(0);
            entity.Property(e => e.StartServerId).HasMaxLength(GameServer.IdMaxLength);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.LeaderAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PartyMember>(entity =>
        {
            entity.ToTable("party_members");
            entity.HasKey(e => e.AccountId);
            entity.Property(e => e.AccountId).ValueGeneratedNever();
            entity.Property(e => e.Ready).HasDefaultValue(false);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Party>().WithMany().HasForeignKey(e => e.PartyId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PartyInvite>(entity =>
        {
            entity.ToTable("party_invites");
            entity.HasKey(e => new { e.PartyId, e.AccountId });
            entity.HasOne<Party>().WithMany().HasForeignKey(e => e.PartyId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Account>().WithMany().HasForeignKey(e => e.InvitedBy).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ModerationLogEntry>(entity =>
        {
            entity.ToTable("moderation_log");
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.Action).HasMaxLength(ModerationLogEntry.ActionMaxLength);
            entity.Property(e => e.Reason).HasMaxLength(ModerationLogEntry.ReasonMaxLength);
            entity.HasIndex(e => new { e.TargetAccountId, e.Id });
        });
    }
}
