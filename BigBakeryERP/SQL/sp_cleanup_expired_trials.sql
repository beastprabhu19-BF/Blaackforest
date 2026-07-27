CREATE OR REPLACE PROCEDURE public.sp_cleanup_expired_trials(IN p_grace_period_days INT DEFAULT 30)
LANGUAGE plpgsql
AS $$
DECLARE
    r_company RECORD;
    r_tenant RECORD;
    r_table RECORD;
    v_sql TEXT;
BEGIN
    -- Loop through all expired trial companies
    FOR r_company IN 
        SELECT "CompanyId"
        FROM tblsubcompany 
        WHERE "IsTrial" = TRUE 
          AND "TrialEndDate" < NOW() - (p_grace_period_days || ' days')::INTERVAL
    LOOP
        RAISE NOTICE 'Cleaning up Company: %', r_company."CompanyId";

        -- 1. Identify and Clean Tenant (Branch) Data
        FOR r_tenant IN 
            SELECT "TenantId" FROM tblbranchmaster WHERE "CompanyId" = r_company."CompanyId"
        LOOP
            -- Find all tables with a 'tenantid' column (case-insensitive search)
            FOR r_table IN
                SELECT table_schema, table_name, column_name
                FROM information_schema.columns
                WHERE table_schema = 'public' 
                  AND LOWER(column_name) = 'tenantid'
            LOOP
                -- Construct dynamic delete query
                v_sql := format('DELETE FROM %I.%I WHERE %I = %L', 
                                r_table.table_schema, r_table.table_name, r_table.column_name, r_tenant."TenantId");
                
                BEGIN
                    EXECUTE v_sql;
                EXCEPTION WHEN OTHERS THEN
                    RAISE NOTICE 'Error deleting from %.%: %', r_table.table_schema, r_table.table_name, SQLERRM;
                END;
            END LOOP;
        END LOOP;

        -- 2. Clean Company Data
        -- Find all tables with a 'companyid' column (case-insensitive search)
        FOR r_table IN
            SELECT table_schema, table_name, column_name
            FROM information_schema.columns
            WHERE table_schema = 'public' 
              AND LOWER(column_name) = 'companyid'
              AND table_name != 'tblsubcompany' -- Don't delete the company yet
        LOOP
             -- Construct dynamic delete query
            v_sql := format('DELETE FROM %I.%I WHERE %I = %L', 
                            r_table.table_schema, r_table.table_name, r_table.column_name, r_company."CompanyId");
            
            BEGIN
                EXECUTE v_sql;
            EXCEPTION WHEN OTHERS THEN
                RAISE NOTICE 'Error deleting from %.%: %', r_table.table_schema, r_table.table_name, SQLERRM;
            END;
        END LOOP;

        -- 3. Finally, delete the company itself
        DELETE FROM tblsubcompany WHERE "CompanyId" = r_company."CompanyId";
        
    END LOOP;
END;
$$;
