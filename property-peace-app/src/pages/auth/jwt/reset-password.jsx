import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { Button } from '@mui/material';

import AuthResetPassword from 'sections/auth/jwt/AuthResetPassword';
import PasswordRecoveryLayout from 'sections/auth/jwt/PasswordRecoveryLayout';
import { authPrimaryButtonSx } from 'sections/auth/jwt/authFormStyles';
import { passwordRecoveryPaths } from 'sections/auth/jwt/passwordRecoveryPaths';

export default function ResetPassword() {
  const [searchParams] = useSearchParams();
  const { state } = useLocation();
  const navigate = useNavigate();
  const token = searchParams.get('token')?.trim();

  // After the server accepts or rejects a token, remove it from the browser URL and history entry.
  const finishReset = (passwordResetComplete) => {
    navigate(passwordRecoveryPaths.resetPassword, { replace: true, state: { passwordResetComplete } });
  };

  if (!token && state?.passwordResetComplete) {
    return (
      <PasswordRecoveryLayout title="Password reset" description="Sign in to Property Peace with your new password." focusTitle>
        <Button
          component={Link}
          to={passwordRecoveryPaths.signIn}
          disableElevation
          fullWidth
          size="large"
          variant="contained"
          sx={authPrimaryButtonSx}
        >
          Sign in
        </Button>
      </PasswordRecoveryLayout>
    );
  }

  if (!token) {
    return (
      <PasswordRecoveryLayout
        title="Request a new reset link"
        description="This password reset link is missing, invalid, or expired."
        focusTitle
      >
        <Button
          component={Link}
          to={passwordRecoveryPaths.forgotPassword}
          disableElevation
          fullWidth
          size="large"
          variant="contained"
          sx={authPrimaryButtonSx}
        >
          Request a new link
        </Button>
      </PasswordRecoveryLayout>
    );
  }

  return (
    <PasswordRecoveryLayout title="Reset your password" description="Choose a new password for your Property Peace account.">
      <AuthResetPassword key={token} token={token} onSuccess={() => finishReset(true)} onInvalidLink={() => finishReset(false)} />
    </PasswordRecoveryLayout>
  );
}
