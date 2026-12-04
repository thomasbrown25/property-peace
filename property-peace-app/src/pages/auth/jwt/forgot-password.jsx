import { Link as RouterLink } from 'react-router-dom';
import { Link } from '@mui/material';
import { ArrowLeftOutlined } from '@ant-design/icons';

import AuthForgotPassword from 'sections/auth/jwt/AuthForgotPassword';
import PasswordRecoveryLayout from 'sections/auth/jwt/PasswordRecoveryLayout';
import { passwordRecoveryPaths } from 'sections/auth/jwt/passwordRecoveryPaths';

export default function ForgotPassword() {
  return (
    <PasswordRecoveryLayout
      title="Forgot your password?"
      description="Enter the email address you use for Property Peace to request a password reset link."
    >
      <AuthForgotPassword />
      <Link
        component={RouterLink}
        to={passwordRecoveryPaths.signIn}
        underline="hover"
        sx={{ display: 'inline-flex', alignItems: 'center', alignSelf: 'center', gap: 1, minHeight: 44, fontWeight: 600 }}
      >
        <ArrowLeftOutlined aria-hidden="true" />
        Back to sign in
      </Link>
    </PasswordRecoveryLayout>
  );
}
