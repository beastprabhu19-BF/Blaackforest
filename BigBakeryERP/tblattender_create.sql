-- Create tblattender table
CREATE TABLE "tblattender" (
    "attid" SERIAL PRIMARY KEY,
    "code" VARCHAR(255),
    "name" VARCHAR(255),
    "phonenumber" VARCHAR(50),
    "TenantId" UUID,
    "CompanyId" UUID
);
