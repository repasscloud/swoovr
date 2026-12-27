namespace Swoovr.Infrastructure.Persistence;

/// <summary>B093: the database itself keeps the ledger append-only, and a rollback never drops one that holds anything.</summary>
public static class BillingGuardSql
{
    public const string Up = """
        CREATE FUNCTION swoovr_billing_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'The billing ledger is append-only'; END $$;
        CREATE TRIGGER billing_entries_no_change BEFORE UPDATE OR DELETE ON billing_entries
            FOR EACH ROW EXECUTE FUNCTION swoovr_billing_append_only();
        CREATE TRIGGER billing_entries_no_truncate BEFORE TRUNCATE ON billing_entries
            FOR EACH STATEMENT EXECUTE FUNCTION swoovr_billing_append_only();
        """;

    public const string BeforeDown = """
        DO $$ BEGIN
            IF EXISTS (SELECT FROM billing_customers) OR EXISTS (SELECT FROM billing_entries) THEN
                RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Billing records exist: recover forward instead of rolling back';
            END IF;
        END $$;
        """;

    public const string OperationsBeforeDown = """
        DO $$ BEGIN
            IF EXISTS (SELECT FROM billing_operations) THEN
                RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Billing operations exist: recover forward instead of rolling back';
            END IF;
        END $$;
        """;

    public const string JobsBeforeDown = """
        DO $$ BEGIN
            IF EXISTS (SELECT FROM billing_events) OR EXISTS (SELECT FROM billing_jobs) THEN
                RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Billing events or jobs exist: recover forward instead of rolling back';
            END IF;
        END $$;
        """;

    public const string AfterDown = "DROP FUNCTION swoovr_billing_append_only();";
}
