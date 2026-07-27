-- 1. Add columns to tblsubcompany (Safe check)
ALTER TABLE public.tblsubcompany 
ADD COLUMN IF NOT EXISTS istrial BOOLEAN DEFAULT FALSE,
ADD COLUMN IF NOT EXISTS trialenddate TIMESTAMP WITHOUT TIME ZONE;

-- 2. Drop existing function to ensure fresh create
DROP FUNCTION IF EXISTS public.create_subcompany_with_user(uuid, character varying, character varying, character varying, character varying, character varying, character varying, character varying, boolean, timestamp without time zone);

-- 3. Create the stored procedure
CREATE OR REPLACE FUNCTION public.create_subcompany_with_user(
    p_companyid uuid,
    p_companyname character varying,
    p_username character varying,
    p_passwordhash character varying,
    p_email character varying,
    p_mobileno character varying,
    p_gstno character varying,
    p_address character varying,
    p_istrial boolean DEFAULT false,
    p_trialenddate timestamp without time zone DEFAULT NULL
)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_companyid UUID;
    v_userid UUID;
BEGIN
    -- Insert into tblsubcompany
    -- NOTE: User confirmed 'CreatedDate' and 'IsActive' do NOT exist in this table.
    -- NOTE: 'CompanyId' is inserted manually from parameter p_companyid.
    INSERT INTO public.tblsubcompany (
        "CompanyId", "CompanyName", "Email", "MobileNo", "GstinNo", "Address", istrial, trialenddate
    ) VALUES (
        p_companyid, p_companyname, p_email, p_mobileno, p_gstno, p_address, p_istrial, p_trialenddate
    ) RETURNING "CompanyId" INTO v_companyid;

    -- Insert into Users (Admin user)
    -- NOTE: User confirmed 'CreatedAt' DOES exist. 'IsActive' does NOT exist.
    -- NOTE: 'UserId' is auto-generated here.
    INSERT INTO public."Users" (
        "UserId", "UserName", "Email", "PasswordHash", "Role", "CompanyId", "CreatedAt"
    ) VALUES (
        gen_random_uuid(), p_username, p_email, p_passwordhash, 'Admin', v_companyid, NOW()
    ) RETURNING "UserId" INTO v_userid;

    RETURN v_companyid;
EXCEPTION
    WHEN unique_violation THEN
        RAISE EXCEPTION 'Username or Company Name already exists.';
    WHEN others THEN
        RAISE;
END;
$function$;
