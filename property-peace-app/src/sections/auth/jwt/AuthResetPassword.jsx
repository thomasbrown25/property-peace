import PropTypes from 'prop-types';
import { useState } from 'react';
import { Alert } from '@mui/material';
import { Box } from '@mui/material';
import { Button } from '@mui/material';
import { FormHelperText } from '@mui/material';
import { IconButton } from '@mui/material';
import { InputAdornment } from '@mui/material';
import { OutlinedInput } from '@mui/material';
import { Stack } from '@mui/material';
import { Typography } from '@mui/material';
import { EyeInvisibleOutlined, EyeOutlined } from '@ant-design/icons';
import { Formik, useField } from 'formik';
import * as Yup from 'yup';

import { isInvalidPasswordResetLink } from 'api/passwordReset';
import useAuth from 'hooks/useAuth';
import { PASSWORD_REQUIREMENTS_TEXT, validatePassword } from 'utils/password-validation';
import { authFieldSx, authLabelSx, authPasswordAdornmentSx, authPasswordToggleSx, authPrimaryButtonSx } from './authFormStyles';

const passwordResetSchema = Yup.object({
  password: Yup.string()
    .required('Enter your new password.')
    .test('password-policy', (password, context) => {
      const message = password && validatePassword(password);
      return message ? context.createError({ message }) : true;
    }),
  confirmPassword: Yup.string()
    .required('Re-enter your new password.')
    .oneOf([Yup.ref('password')], 'Passwords must match.')
});

function ResetPasswordField({ name, label, hint, visibilityLabel = label.toLowerCase() }) {
  const [field, { error, touched }] = useField(name);
  const [visible, setVisible] = useState(false);
  const id = `${name}-reset`;
  const fieldError = touched && error;
  const describedBy = [hint && `${id}-hint`, fieldError && `${id}-error`].filter(Boolean).join(' ') || undefined;

  return (
    <Box>
      <Typography component="label" htmlFor={id} variant="body2" sx={authLabelSx}>
        {label}
      </Typography>
      <OutlinedInput
        {...field}
        fullWidth
        required
        id={id}
        type={visible ? 'text' : 'password'}
        autoComplete="new-password"
        error={Boolean(fieldError)}
        aria-describedby={describedBy}
        endAdornment={
          <InputAdornment position="end" sx={authPasswordAdornmentSx}>
            <IconButton
              aria-label={`${visible ? 'Hide' : 'Show'} ${visibilityLabel}`}
              type="button"
              onClick={() => setVisible(!visible)}
              onMouseDown={(event) => event.preventDefault()}
              sx={authPasswordToggleSx}
            >
              {visible ? <EyeInvisibleOutlined aria-hidden="true" /> : <EyeOutlined aria-hidden="true" />}
            </IconButton>
          </InputAdornment>
        }
        sx={authFieldSx}
      />
      {fieldError && (
        <FormHelperText error id={`${id}-error`}>
          {fieldError}
        </FormHelperText>
      )}
      {hint && (
        <Typography id={`${id}-hint`} variant="body2" color="text.secondary" sx={{ mt: 0.75, lineHeight: 1.5 }}>
          {hint}
        </Typography>
      )}
    </Box>
  );
}

ResetPasswordField.propTypes = {
  name: PropTypes.string.isRequired,
  label: PropTypes.string.isRequired,
  hint: PropTypes.string,
  visibilityLabel: PropTypes.string
};

export default function AuthResetPassword({ token, onSuccess, onInvalidLink }) {
  const { completePasswordReset } = useAuth();

  return (
    <Formik
      initialValues={{ password: '', confirmPassword: '' }}
      validationSchema={passwordResetSchema}
      onSubmit={async ({ password }, { setStatus }) => {
        setStatus(undefined);
        try {
          await completePasswordReset(token, password);
        } catch (error) {
          if (isInvalidPasswordResetLink(error)) {
            onInvalidLink();
            return;
          }
          if (error?.status === 400 && error.message) {
            setStatus(error.message);
          } else if (error?.status === 429) {
            setStatus('Too many reset attempts. Please wait before trying again.');
          } else {
            setStatus('We couldn’t reset your password right now. Please try again in a moment.');
          }
          return;
        }
        onSuccess();
      }}
    >
      {({ handleSubmit, isSubmitting, status }) => (
        <Stack component="form" noValidate onSubmit={handleSubmit} spacing={2}>
          <ResetPasswordField name="password" label="New password" hint={PASSWORD_REQUIREMENTS_TEXT} />
          <ResetPasswordField name="confirmPassword" label="Confirm new password" visibilityLabel="password confirmation" />
          {status && <Alert severity="error">{status}</Alert>}
          <Button
            disableElevation
            disabled={isSubmitting}
            fullWidth
            size="large"
            type="submit"
            variant="contained"
            sx={authPrimaryButtonSx}
          >
            {isSubmitting ? 'Resetting password…' : 'Reset password'}
          </Button>
        </Stack>
      )}
    </Formik>
  );
}

AuthResetPassword.propTypes = {
  token: PropTypes.string.isRequired,
  onSuccess: PropTypes.func.isRequired,
  onInvalidLink: PropTypes.func.isRequired
};
