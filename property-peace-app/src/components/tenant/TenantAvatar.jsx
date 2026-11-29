import PropTypes from 'prop-types';
import { alpha, Avatar } from '@mui/material';

const NAVY = '#061e35';

const read = (object, camel, pascal) => object?.[camel] ?? object?.[pascal];

export function getTenantAvatarName(tenant) {
  return `${read(tenant, 'firstname', 'Firstname') || ''} ${read(tenant, 'lastname', 'Lastname') || ''}`.trim();
}

export function getTenantAvatarInitials(tenant, name) {
  const resolvedName = name || getTenantAvatarName(tenant);
  if (!resolvedName) return '?';

  return resolvedName
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part[0])
    .join('')
    .toUpperCase();
}

export function getTenantAvatarImage(tenant, fallbackImageUrl) {
  return read(tenant, 'profileImageUrl', 'ProfileImageUrl') || fallbackImageUrl || null;
}

export default function TenantAvatar({ tenant, name, imageUrl, size = 40, fontSize = '0.78rem', sx, ...props }) {
  const resolvedName = name || getTenantAvatarName(tenant) || 'Tenant';
  const resolvedImageUrl = getTenantAvatarImage(tenant, imageUrl);
  const additionalSx = Array.isArray(sx) ? sx : [sx];

  return (
    <Avatar
      src={resolvedImageUrl || undefined}
      alt={resolvedName}
      sx={[
        (theme) => ({
          width: size,
          height: size,
          bgcolor: alpha(theme.palette.primary.main, 0.1),
          color: theme.palette.mode === 'dark' ? theme.palette.primary.light : NAVY,
          fontSize,
          fontWeight: 750,
          flexShrink: 0
        }),
        ...additionalSx.filter(Boolean)
      ]}
      {...props}
    >
      {getTenantAvatarInitials(tenant, resolvedName)}
    </Avatar>
  );
}

TenantAvatar.propTypes = {
  tenant: PropTypes.object,
  name: PropTypes.string,
  imageUrl: PropTypes.string,
  size: PropTypes.number,
  fontSize: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  sx: PropTypes.oneOfType([PropTypes.object, PropTypes.array, PropTypes.func])
};
