import { getManagementGridTableStyles } from 'themes/tableStyles';

export const financeGridColumns = {
  expenses: 'minmax(150px, 1.55fr) minmax(120px, 1.05fr) minmax(106px, .8fr) minmax(80px, .62fr) 36px',
  payments: 'minmax(160px, 1.45fr) minmax(125px, 1.05fr) minmax(126px, .82fr) minmax(82px, .58fr) 36px',
  upcoming: 'minmax(150px, 1.45fr) minmax(120px, 1fr) minmax(106px, .8fr) minmax(82px, .58fr) minmax(104px, .7fr)',
  review: 'minmax(150px, 1.25fr) minmax(154px, 1fr) minmax(115px, .8fr) minmax(80px, .55fr)'
};

export function getFinanceTableStyles(theme) {
  const styles = getManagementGridTableStyles(theme);
  return {
    ...styles,
    row: { ...styles.row, py: { xs: 1, md: 0.75 } }
  };
}
