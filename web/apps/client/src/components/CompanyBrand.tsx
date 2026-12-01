import { useLoad } from '../../../../shared/hooks';
import { LogoMark } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { useMe } from '../me';

/** The company's logo (a signed link, fetched when the branding says there is one) and display name, for the top bar. */
export function CompanyBrand() {
  const me = useMe();
  const { documents } = useAssetApis();
  const branding = me.branding;
  const name = branding?.displayName || me.company.name;
  const hasLogo = Boolean(branding?.logoUrl);
  const [logo] = useLoad(() => (hasLogo ? documents.logo() : Promise.resolve(null)), [documents, hasLogo, branding?.logoRevision]);
  return (
    <div className="topbar-brand">
      {logo.data ? <img className="topbar-logo" src={logo.data.url} alt="" /> : <LogoMark size={26} fill="var(--text)" />}
      <span className="topbar-company">{name}</span>
    </div>
  );
}
