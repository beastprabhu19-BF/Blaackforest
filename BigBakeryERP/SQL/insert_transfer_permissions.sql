-- Insert Screens if they don't exist
INSERT INTO public."tblScreen" ("ScreenName", "UrlPath", "IsActive", "Module")
VALUES 
('Production to Production Transfer', '/ProductionGoodsTransfer_Production', TRUE, 'Kitchen/Store'),
('Store to Store Transfer', '/StoreGoodsTransfer_Store', TRUE, 'Kitchen/Store'),
('Branch to Branch Transfer', '/BranchGoodsTransfer_Branch', TRUE, 'Kitchen/Store')
ON CONFLICT ("UrlPath") DO NOTHING;

-- Grant Access to Admin Role (Assuming RoleId 1 is Admin, adjust if necessary)
-- You might need to check your tblrole table to confirm the ID for 'Admin'
DO $$
DECLARE
    admin_role_id INT;
BEGIN
    SELECT "RoleId" INTO admin_role_id FROM public."tblrole" WHERE "RoleName" = 'Admin' LIMIT 1;

    -- Production to Production
    INSERT INTO public."tblRoleScreenAccess" ("RoleId", "ScreenId", "CanView", "CanAdd", "CanEdit", "CanDelete")
    SELECT admin_role_id, "ScreenId", TRUE, TRUE, TRUE, TRUE
    FROM public."tblScreen" WHERE "UrlPath" = '/ProductionGoodsTransfer_Production'
    ON CONFLICT ("RoleId", "ScreenId") DO UPDATE SET "CanView" = TRUE;

    -- Store to Store
    INSERT INTO public."tblRoleScreenAccess" ("RoleId", "ScreenId", "CanView", "CanAdd", "CanEdit", "CanDelete")
    SELECT admin_role_id, "ScreenId", TRUE, TRUE, TRUE, TRUE
    FROM public."tblScreen" WHERE "UrlPath" = '/StoreGoodsTransfer_Store'
    ON CONFLICT ("RoleId", "ScreenId") DO UPDATE SET "CanView" = TRUE;

    -- Branch to Branch
    INSERT INTO public."tblRoleScreenAccess" ("RoleId", "ScreenId", "CanView", "CanAdd", "CanEdit", "CanDelete")
    SELECT admin_role_id, "ScreenId", TRUE, TRUE, TRUE, TRUE
    FROM public."tblScreen" WHERE "UrlPath" = '/BranchGoodsTransfer_Branch'
    ON CONFLICT ("RoleId", "ScreenId") DO UPDATE SET "CanView" = TRUE;
END $$;
