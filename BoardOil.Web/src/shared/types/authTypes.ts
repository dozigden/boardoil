export type AuthUser = {
  id: number;
  userName: string;
  displayName: string;
  role: 'Admin' | 'Standard' | string;
  experimentalFeaturesEnabled: boolean;
  hasUnreadAnnouncement: boolean;
};

export type AuthSession = {
  user: AuthUser;
  accessTokenExpiresAtUtc: string;
  refreshTokenExpiresAtUtc: string;
};

export type CsrfTokenDto = {
  csrfToken: string;
  userId: number;
};

export type BootstrapStatusDto = {
  requiresInitialAdminSetup: boolean;
};

export type ManagedUser = {
  id: number;
  userName: string;
  displayName: string;
  email: string;
  role: 'Admin' | 'Standard' | string;
  identityType: 'User' | 'Client' | string;
  profileImageRelativePath?: string | null;
  isActive: boolean;
  createdAtUtc: string;
  updatedAtUtc: string;
};

export type ClientAccount = {
  id: number;
  userName: string;
  displayName: string;
  email: string;
  role: 'Admin' | 'Standard' | string;
  profileImageRelativePath?: string | null;
  isActive: boolean;
  createdAtUtc: string;
  updatedAtUtc: string;
};

export type UserDirectoryEntry = {
  id: number;
  userName: string;
  displayName: string;
  isActive: boolean;
};

export type OwnUserProfile = {
  id: number;
  userName: string;
  displayName: string;
  email: string;
  role: 'Admin' | 'Standard' | string;
  experimentalFeaturesEnabled: boolean;
  mcpCardPreviewsEnabled: boolean;
};

export type UserProfileEditModel = {
  displayName: string;
  email: string;
  experimentalFeaturesEnabled: boolean;
  mcpCardPreviewsEnabled: boolean;
};

export type UserProfileImage = {
  id: number;
  contentType: string;
  relativePath: string;
  byteLength: number;
  width: number;
  height: number;
  createdAtUtc: string;
  updatedAtUtc: string;
};

export type AccessTokenScope = 'mcp:read' | 'mcp:write' | 'mcp:diagnostics:read' | 'api:read' | 'api:write' | 'api:admin' | 'api:system' | string;

export type AccessToken = {
  id: number;
  name: string;
  tokenPrefix: string;
  scopes: AccessTokenScope[];
  createdAtUtc: string;
  expiresAtUtc: string | null;
  lastUsedAtUtc: string | null;
  revokedAtUtc: string | null;
};

export type CreatedAccessToken = {
  token: AccessToken;
  plainTextToken: string;
};

export type CreateAccessTokenRequest = {
  name: string;
  expiresInDays: number | null;
  scopes: AccessTokenScope[];
};

export type CreateClientAccountRequest = {
  userName: string;
  displayName: string;
  email: string;
  role: 'Admin' | 'Standard' | string;
  tokenName?: string | null;
  expiresInDays?: number | null;
  scopes?: AccessTokenScope[] | null;
};

export type CreateManagedUserRequest = {
  userName: string;
  displayName: string;
  email: string;
  password: string;
  role: 'Admin' | 'Standard' | string;
};

export type UpdateManagedUserRequest = {
  displayName: string;
  email: string;
  role: 'Admin' | 'Standard' | string;
  isActive: boolean;
};

export type UpdateClientAccountRequest = {
  displayName: string;
  email: string;
  role: 'Admin' | 'Standard' | string;
  isActive: boolean;
};

export type CreateClientAccessTokenRequest = {
  name: string;
  expiresInDays: number | null;
  scopes: AccessTokenScope[];
};

export type CreatedClientAccount = {
  account: ClientAccount;
  token: CreatedAccessToken;
};
