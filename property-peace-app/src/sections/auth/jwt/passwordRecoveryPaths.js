import { APP_AUTH, AuthProvider } from 'config';

const jwtPrefix = APP_AUTH === AuthProvider.JWT ? '' : '/jwt';

export const passwordRecoveryPaths = {
  signIn: `${jwtPrefix}/login`,
  forgotPassword: `${jwtPrefix}/forgot-password`,
  checkMail: `${jwtPrefix}/check-mail`,
  resetPassword: `${jwtPrefix}/reset-password`
};
