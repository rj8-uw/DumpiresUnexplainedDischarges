namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// A blank Skyline document with no spectral library, used as the scratch document for reading isolation
/// windows. SkylineCmd --new would use Skyline's saved default settings, which can carry a large library from
/// the last document the user had open; loading it made --new hang (Skyline-daily 26.1.2.343, 2026-12-16).
/// </summary>
public static class BlankDocument
{
    public const string Sky = """
        <?xml version="1.0" encoding="utf-8"?>
        <srm_settings format_version="26.11" software_version="Skyline-daily (64-bit) 26.1.2.343 (6ec4321c05)">
          <settings_summary name="Default">
            <peptide_settings>
              <enzyme name="Trypsin" cut="KR" no_cut="P" sense="C" />
              <digest_settings max_missed_cleavages="1" />
              <peptide_prediction use_measured_rts="false" measured_rt_window="2" />
              <peptide_filter start="0" min_length="8" max_length="35" auto_select="true">
                <peptide_exclusions />
              </peptide_filter>
              <peptide_libraries pick="library" />
              <peptide_modifications max_variable_mods="3" max_neutral_losses="1" internal_standard="none">
                <static_modifications>
                  <static_modification name="Carbamidomethyl (C)" aminoacid="C" formula="H3C2NO" unimod_id="4" short_name="CAM" />
                  <static_modification name="Oxidation (P)" aminoacid="P" variable="true" formula="O" unimod_id="35" short_name="Oxi" />
                  <static_modification name="Oxidation (K)" aminoacid="K" variable="true" formula="O" unimod_id="35" short_name="Oxi" />
                  <static_modification name="Glucosylgalactosyl (K)" aminoacid="K" variable="true" formula="H20C12O11" unimod_id="393" short_name="OH2">
                    <potential_loss formula="H20C12O11" massdiff_monoisotopic="340.100562" massdiff_average="340.2824" />
                  </static_modification>
                  <static_modification name="Galactosyl (K)" aminoacid="K" variable="true" formula="H10C6O6" unimod_id="907" short_name="OH1" />
                </static_modifications>
                <heavy_modifications />
              </peptide_modifications>
              <quantification weighting="none" fit="none" normalization="none" ms_level="2" />
              <protein_association group_proteins="true" />
              <imputation>
                <alignment type="none" />
              </imputation>
            </peptide_settings>
            <transition_settings>
              <transition_prediction precursor_mass_type="Monoisotopic" fragment_mass_type="Monoisotopic" optimize_by="None" />
              <transition_filter precursor_charges="2,3,4,5,6" product_charges="1" precursor_adducts="[M+],[M+2H],[M+3H],[M+4H],[M+5H],[M+6H]" product_adducts="[M+],[M+2H],[M+3H],[M+4H],[M+5H],[M+6H]" fragment_types="p" small_molecule_fragment_types="f,p" fragment_range_first="m/z &gt; precursor" fragment_range_last="3 ions" precursor_mz_window="0" auto_select="true">
                <measured_ion name="N-terminal to Proline" cut="P" sense="N" min_length="3" />
              </transition_filter>
              <transition_libraries ion_match_tolerance="0.5" min_ion_count="4" ion_count="30" pick_from="all" />
              <transition_integration integrate_all="true" />
              <transition_instrument min_mz="50" max_mz="2000" mz_match_tolerance="0.055" />
              <transition_full_scan acquisition_method="DIA" product_mass_analyzer="centroided" product_res="10" precursor_isotopes="Count" precursor_isotope_filter="5" include_minus_one_precursor="true" precursor_mass_analyzer="centroided" precursor_res="30" retention_time_filter_type="ms2_ids" retention_time_filter_length="2">
                <isotope_enrichments name="Default">
                  <atom_percent_enrichment symbol="H'">0.98</atom_percent_enrichment>
                  <atom_percent_enrichment symbol="C'">0.995</atom_percent_enrichment>
                  <atom_percent_enrichment symbol="N'">0.995</atom_percent_enrichment>
                  <atom_percent_enrichment symbol="O&quot;">0.99</atom_percent_enrichment>
                  <atom_percent_enrichment symbol="O'">0.99</atom_percent_enrichment>
                </isotope_enrichments>
                <isolation_scheme name="Results only" />
              </transition_full_scan>
            </transition_settings>
            <data_settings document_guid="07eba75a-8e21-4910-9e0c-f30e11ed39b5" audit_logging="true">
              <annotation name="Condition" targets="replicate" type="text" />
            </data_settings>
          </settings_summary>
        </srm_settings>
        """;
}
