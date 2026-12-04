import { Link } from 'react-router-dom';
import { Button } from '@mui/material';
import { Stack } from '@mui/material';

import PasswordRecoveryLayout from 'sections/auth/jwt/PasswordRecoveryLayout';
import { authPrimaryButtonSx, authSecondaryButtonSx } from 'sections/auth/jwt/authFormStyles';
import { passwordRecoveryPaths } from 'sections/auth/jwt/passwordRecoveryPaths';

export default function CheckMail() {
  return (
    <PasswordRecoveryLayout
      title="Check your email"
      description="If the address matches an account, you’ll receive a link to reset your password. Check your spam folder if it doesn’t arrive."
      focusTitle
    >
      <Stack spacing={1.5}>
        <Button
          component={Link}
          to={passwordRecoveryPaths.signIn}
          disableElevation
          fullWidth
          size="large"
          variant="contained"
          sx={authPrimaryButtonSx}
        >
          Back to sign in
        </Button>
        <Button
          component={Link}
          to={passwordRecoveryPaths.forgotPassword}
          fullWidth
          size="large"
          variant="outlined"
          sx={authSecondaryButtonSx}
        >
          Request another link
        </Button>
      </Stack>
    </PasswordRecoveryLayout>
  );
}
